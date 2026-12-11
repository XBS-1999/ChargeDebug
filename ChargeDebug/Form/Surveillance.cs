// =============================================================================
// 文件：Surveillance.cs
// 页面：监控管理（软件启动后默认打开的首页）
//
// 页面结构（自上而下）：
//   1) 顶部按钮条 panelControl5：开始测试 / 停止测试（对勾选的模块批量下发启动、停止）
//   2) 模块区 layoutControl：按“设备 × 通道”动态生成若干个 Module 卡片，
//      每个卡片 400×700，按每行最多 4 个排列，超出自动换行并整体居中。
//   3) 数据源：SQLite（设备表 Equipment、DBC 报文表 Messages/Signals、Modbus 信号表 ModbusSignals）
//
// 本次重写约定：
//   · 只做“结构梳理 + 注释补全 + 多行模块对齐修复”，对外方法名、参数、调用关系保持不变；
//   · 每个方法前写明职责、输入输出与调用时机，关键分支就地注释原因；
//   · 删除了原文件中被注释掉的死代码（如 //int totalWidth = 0、//userControl.Start()），
//     逻辑上等价的说明改为文字注释，不影响运行结果。
// =============================================================================

using ChargeDebug.Service;
using DataModel;
using DevExpress.Utils.Extensions;
using DevExpress.XtraEditors;
using DevExpress.XtraEditors.Controls;
using DevExpress.XtraLayout;
using DevExpress.XtraLayout.Utils;
using System.Data.SQLite;

#pragma warning disable

namespace ChargeDebug.Form
{
    /// <summary>
    /// 监控管理页面。
    ///
    /// 负责把“设备配置”翻译成“通道卡片”：一台 2 通道充放电设备会生成 2 个 Module，
    /// 一个电能表只生成 1 个 Module。每个 Module 自己负责界面显示、报文接收与曲线，
    /// 本页面只做三件事：
    /// 1) 从数据库读出设备与信号定义，按通道切分后交给 Module；
    /// 2) 用 DevExpress LayoutControl 把 Module 排成“每行最多 4 个”的网格并居中；
    /// 3) 提供批量启动/停止、发送使能、周期对时等页面级控制。
    /// </summary>
    public partial class Surveillance : XtraUserControl
    {
        #region 一、字段与常量

        // ---------- 布局相关 ----------
        /// <summary>模块区总的布局控件，Dock=Fill，挂在 panelControl4 里。</summary>
        private LayoutControl layoutControl;

        /// <summary>根组：垂直排列“一行一个 LayoutControlGroup”。</summary>
        private LayoutControlGroup rootGroup;

        /// <summary>当前正在填充的那一行（水平排列一行内的模块与间隔）。</summary>
        private LayoutControlGroup horizontalGroup;

        /// <summary>
        /// 当前行的左侧空白项，用于把整行推到中间。
        /// 注意：DevExpress 的 LayoutItem 只能挂在一个父组下，多行共用同一个实例时，
        /// 后一行会把它从上一行“抢走”，表现为第二行从 x=0 开始、与第一行对不齐，
        /// 所以每一行都必须 new 一个自己的实例（见 rowLeftSpaces）。
        /// </summary>
        private EmptySpaceItem leftSpaceItem;

        /// <summary>模块之间的间隔（每个模块各建一个）。</summary>
        private EmptySpaceItem middleSpaceItem;

        /// <summary>行与行之间的竖向间隔（高度固定 20）。</summary>
        private EmptySpaceItem topSpaceItem;

        /// <summary>
        /// 所有行的左侧空白项集合。布局建完后统一按“最宽一行”的宽度给它们赋同一个左边距，
        /// 保证第二行第一个模块正好落在第一行第一个模块的正下方。
        /// </summary>
        private readonly List<EmptySpaceItem> rowLeftSpaces = new List<EmptySpaceItem>();

        // ---------- 面板容器 ----------
        /// <summary>最外层容器，占满整个用户控件。</summary>
        private PanelControl panelControl3;

        /// <summary>模块区容器，占满 panelControl3 的剩余空间（顶部按钮条之下）。</summary>
        private PanelControl panelControl4;

        /// <summary>顶部按钮条容器，高 50，停靠在 panelControl3 顶部。</summary>
        private PanelControl panelControl5;

        // ---------- 顶部按钮 ----------
        /// <summary>批量启动：对已勾选的模块统一下发启动流程。</summary>
        private SimpleButton btnStartTest;

        /// <summary>批量停止：对已勾选的模块统一下发停机流程。</summary>
        private SimpleButton btnStopTest;

        /// <summary>预留的按钮条布局组（当前未使用，保留字段以兼容后续界面调整）。</summary>
        private LayoutControlGroup btnBarGroup;

        // ---------- 业务数据 ----------
        /// <summary>本页面要显示的设备清单（充放电设备 + 电能表 + 电池BMS）。</summary>
        private List<EquipmentModel> surequipmentList = new List<EquipmentModel>();

        /// <summary>
        /// 设备对时定时器：key = 设备索引（DeviceIndex），value = 1 秒周期的定时器。
        /// 只对 CAN 总线设备创建，Modbus 设备与电能表跳过。
        /// </summary>
        private readonly Dictionary<int, System.Threading.Timer> _deviceTimers =
            new Dictionary<int, System.Threading.Timer>();

        /// <summary>本页面所有设备的通道总数（仅统计充放电设备，电能表/BMS 不计入）。</summary>
        private static int channels = 0;

        /// <summary>当前设备的协议类型：字符串常量 "CAN总线" 或 "MODBUS"，由数据库读出。</summary>
        private string protocolType = "";

        /// <summary>数据库文件路径，由主窗体传入。</summary>
        private string dbcPath = "";

        /// <summary>模块发送总开关：进入在线升级等独占操作时置 false，暂停所有模块发帧。</summary>
        private bool _enabled = true;

        /// <summary>当前登录用户的权限文本（管理员 / 操作员 / 普通用户），透传给每个 Module。</summary>
        private string _userPermissions;

        /// <summary>
        /// 批量启动配置窗口。整个页面只保留一个实例：
        /// 一次“开始测试”只让用户填一次参数，所有选中模块共用同一份保护参数。
        /// </summary>
        private static StartConfiguration _globalStartConfigForm;

        /// <summary>本页面创建出来的全部 Module 引用，用于统一释放和统一控发送。</summary>
        private readonly List<Module> _modules = new List<Module>();

        /// <summary>每行最多放几个模块：4 × 400 = 1600，超过窗口宽度会出横向滚动条。</summary>
        private const int ModulesPerRow = 4;

        /// <summary>单个模块卡片的宽度（与 LayoutControlItem 的 Min/MaxSize 保持一致）。</summary>
        private const int ModuleWidth = 400;

        /// <summary>单个模块卡片的高度。</summary>
        private const int ModuleHeight = 700;

        #endregion

        #region 二、构造与初始化

        /// <summary>
        /// 构造函数。
        /// 注意：这里只做“记住参数 + 过滤设备清单 + 初始化控件树”，
        /// 真正生成模块卡片放到 Load 事件里做，因为生成过程要读数据库、创建几十个控件，
        /// 放在构造函数里会拖慢主窗体打开速度，也拿不到最终的控件尺寸。
        /// </summary>
        /// <param name="dbPath">数据库文件路径（ChargeDebug.db3）</param>
        /// <param name="equipmentList">主窗体读到的全部设备配置</param>
        /// <param name="userPermissions">当前用户权限文本，透传给 Module 决定按钮是否可用</param>
        public Surveillance(string dbPath, List<EquipmentModel> equipmentList, string userPermissions)
        {
            dbcPath = dbPath;
            _userPermissions = userPermissions;

            // 先筛出本页面关心的设备（充放电设备、电能表、电池BMS），后续都读 surequipmentList
            DeviceConfig(equipmentList);

            InitializeComponent();

            // 页面首次显示时再建模块：此时才拿得到 layoutControl 的实际宽度，居中才准
            this.Load += (s, e) => AddDynamicUserControls();
        }

        /// <summary>
        /// 创建页面的静态骨架：三层面板 + 顶部两个按钮 + 空的 LayoutControl 与根组。
        /// 每次重建模块都会重新调用一次本方法，因此这里的所有控件都必须 new 出来，
        /// 不能复用字段里的旧实例（旧实例已在 DisposeLayoutResources 中释放）。
        /// </summary>
        private void InitializeUI()
        {
            // ---------- 第 1 层：占满整个页面的容器 ----------
            panelControl3 = new PanelControl();
            panelControl3.Dock = DockStyle.Fill;
            panelControl3.BorderStyle = BorderStyles.NoBorder;
            panelControl3.Padding = new System.Windows.Forms.Padding(0);
            panelControl3.Margin = new System.Windows.Forms.Padding(0);
            this.Controls.Add(panelControl3);

            // ---------- 第 2 层：模块区容器（Fill 必须比 Top 先加，否则会被顶掉高度） ----------
            panelControl4 = new PanelControl();
            panelControl4.Dock = DockStyle.Fill;
            panelControl4.BorderStyle = BorderStyles.NoBorder;
            panelControl4.Padding = new System.Windows.Forms.Padding(0);
            panelControl4.Margin = new System.Windows.Forms.Padding(0);
            panelControl3.Controls.Add(panelControl4);

            // ---------- 第 2 层：顶部按钮条 ----------
            panelControl5 = new PanelControl();
            panelControl5.Dock = DockStyle.Top;
            panelControl5.Height = 50;
            panelControl5.BorderStyle = BorderStyles.NoBorder;
            panelControl5.Padding = new System.Windows.Forms.Padding(0);
            panelControl5.Margin = new System.Windows.Forms.Padding(0);
            panelControl3.Controls.Add(panelControl5);

            // 两个按钮用绝对坐标摆位（沿用原界面位置，不再改动视觉）
            btnStartTest = new SimpleButton
            {
                Text = "开始测试",
                Width = 100,
                Height = 30,
                Location = new Point(600, 10),
                Enabled = true
            };
            btnStopTest = new SimpleButton
            {
                Text = "停止测试",
                Width = 100,
                Height = 30,
                Location = new Point(750, 10),
                Enabled = true
            };

            btnStartTest.Click += btnStartTest_Click;
            btnStopTest.Click += btnStopTest_Click;

            panelControl5.Controls.Add(btnStartTest);
            panelControl5.Controls.Add(btnStopTest);

            // ---------- 模块区：LayoutControl ----------
            layoutControl = new LayoutControl();
            layoutControl.Dock = DockStyle.Fill;
            layoutControl.AllowCustomization = false;   // 禁止用户拖动改布局，避免现场把界面拖乱
            panelControl4.Controls.Add(layoutControl);

            // 根组垂直排列：里面每一行是 rootGroup 的一个子组
            rootGroup = new LayoutControlGroup
            {
                GroupBordersVisible = false,
                TextVisible = false,
                DefaultLayoutType = LayoutType.Vertical
            };
            layoutControl.Root = rootGroup;

            // 顶部留白 30，避免第一个卡片贴着按钮条
            topSpaceItem = new EmptySpaceItem
            {
                SizeConstraintsType = SizeConstraintsType.Custom,
                MaxSize = new Size(0, 30),
                MinSize = new Size(0, 30)
            };
            rootGroup.Add(topSpaceItem);

            // 第一行：先建空组，等 AddDynamicUserControls 往里塞“左空白 + 模块 + 间隔”
            horizontalGroup = new LayoutControlGroup
            {
                GroupBordersVisible = false,
                TextVisible = false,
                DefaultLayoutType = LayoutType.Horizontal
            };
            rootGroup.Add(horizontalGroup);
        }

        #endregion

        #region 三、批量启动 / 批量停止

        /// <summary>
        /// “开始测试”按钮：对页面上所有打了勾的模块执行启动。
        ///
        /// 流程：收集勾选模块 → 没有就提示 → 弹出一次统一的参数配置窗口 →
        /// 把配置写进 Module.GlobalProtectionParam（所有模块共用）→ 逐个 await 启动。
        /// DC 优先：有 DC 通道走直流启动流程，否则走交流启动流程。
        /// </summary>
        private async void btnStartTest_Click(object sender, EventArgs e)
        {
            var selectModules = GetAllModuleControls(this).Where(m => m.IsModuleSelected).ToList();
            if (selectModules.Count == 0)
            {
                XtraMessageBox.Show("请先勾选需要启动的模块！");
                return;
            }

            // 全局只弹一次配置窗口：多个模块共用同一份保护参数，避免逐台重复填
            if (_globalStartConfigForm == null || _globalStartConfigForm.IsDisposed)
            {
                _globalStartConfigForm = new StartConfiguration("批量启动配置", "统一参数设置", true);
            }

            if (_globalStartConfigForm.ShowDialog() != DialogResult.OK)
            {
                return;
            }

            // 参数落到静态字段，Module 启动时直接读，不再各自弹窗
            Module.GlobalProtectionParam = _globalStartConfigForm.Configuration;

            // 逐个启动：必须 await，否则多台设备会同时下发，报文相互干扰
            foreach (var mod in selectModules)
            {
                if (mod._hasDCChannel)
                {
                    await mod.RunStartWithSharedParam();
                }
                else if (mod._hasACChannel)
                {
                    await mod.RunACStartWithSharedParam();
                }
            }
        }

        /// <summary>
        /// “停止测试”按钮：确认后对页面上所有勾选的模块下发停机。
        /// 停机是同步调用（Module.Stop 内部自己处理状态机），这里不再 await。
        /// </summary>
        private async void btnStopTest_Click(object sender, EventArgs e)
        {
            var selectModules = GetAllModuleControls(this).Where(m => m.IsModuleSelected).ToList();
            if (selectModules.Count == 0)
            {
                XtraMessageBox.Show("未勾选任何模块！");
                return;
            }

            // 停机属于不可逆操作，全局只确认一次
            if (XtraMessageBox.Show("确定批量停止所有选中设备？", "停机确认",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            {
                return;
            }

            foreach (var mod in selectModules)
            {
                mod.Stop(null, EventArgs.Empty);
            }
        }

        #endregion

        #region 四、设备清单处理

        /// <summary>
        /// 从主窗体传入的全部设备里，筛出本页面需要显示的设备，并统计通道总数。
        ///
        /// 规则：
        /// · 充放电设备：加入清单，并按 max(AC通道数, DC通道数) 累加通道总数；
        /// · 电能表 / 电池BMS：加入清单，但不计通道（它们在页面上各占 1 个卡片）。
        /// 其他设备类型（采集仪等）本页面不显示。
        /// </summary>
        /// <param name="equipmentList">主窗体读到的全部设备配置</param>
        private void DeviceConfig(List<EquipmentModel> equipmentList)
        {
            channels = 0;          // 每次重算前先清零，避免多次刷新累加
            surequipmentList.Clear();

            foreach (var equipmentLists in equipmentList)
            {
                if (equipmentLists.DeviceType == "充放电设备")
                {
                    surequipmentList.Add(equipmentLists);

                    // 一台设备同时可能有 AC 和 DC 通道，卡片数取两者较大值
                    int channel = Math.Max(Convert.ToByte(equipmentLists.ACNumber),
                                           Convert.ToByte(equipmentLists.DCNumber));
                    channels += channel;
                }
                else if (equipmentLists.DeviceType == "电能表" || equipmentLists.DeviceType == "电池BMS")
                {
                    surequipmentList.Add(equipmentLists);
                }
            }
        }

        /// <summary>
        /// 设备配置变更后的整体刷新入口（设备管理页保存后由主窗体调用）。
        ///
        /// 顺序很重要：停定时器 → 释放旧 Module → 释放旧布局 → 重算设备清单 →
        /// 清空控件树 → 重建。任何一步颠倒都会出现“旧控件还挂在已释放的组上”的异常。
        /// </summary>
        /// <param name="equipmentList">最新的设备配置</param>
        public void UpdateDcNumber(List<EquipmentModel> equipmentList)
        {
            // 1. 先停定时器：定时器回调里还会访问 Module，必须先断掉
            foreach (var timer in _deviceTimers.Values)
            {
                timer?.Change(Timeout.Infinite, Timeout.Infinite);
                timer?.Dispose();
            }
            _deviceTimers.Clear();

            // 2. 释放旧模块（内部会先关发送再 Dispose）
            DisposeOldModules();

            // 3. 释放旧布局（布局项、空白项、LayoutControl 全部释放）
            DisposeLayoutResources();

            // 4. 重新筛选设备清单
            DeviceConfig(equipmentList);

            // 5. 清空控件树，交给 AddDynamicUserControls 重新搭建
            this.Controls.Clear();

            AddDynamicUserControls();
        }

        #endregion

        #region 五、资源释放

        /// <summary>
        /// 释放布局相关资源。
        /// 释放顺序：按钮 → 空白项 → 行组 → 根组 → LayoutControl。
        /// 必须“由内向外”，否则 LayoutControl 销毁时会再去访问已释放的子项而报错。
        /// 整个过程包在 try/catch 里：关闭程序时这里出错不应该阻断退出。
        /// </summary>
        private void DisposeLayoutResources()
        {
            try
            {
                if (btnStartTest != null) btnStartTest.Dispose();
                if (btnStopTest != null) btnStopTest.Dispose();
                btnStartTest = null;
                btnStopTest = null;

                // 模块之间的间隔项
                if (middleSpaceItem != null)
                {
                    middleSpaceItem.Dispose();
                    middleSpaceItem = null;
                }

                // 当前行的左空白项
                if (leftSpaceItem != null)
                {
                    leftSpaceItem.Dispose();
                    leftSpaceItem = null;
                }

                // 各行独立的左空白项：只需清引用，实例已随行组一起释放
                if (rowLeftSpaces != null)
                {
                    rowLeftSpaces.Clear();
                }

                // 行间竖向间隔
                if (topSpaceItem != null)
                {
                    topSpaceItem.Dispose();
                    topSpaceItem = null;
                }

                // 最后一个行组（前面的行组已挂在 rootGroup 下，由 rootGroup 递归释放）
                if (horizontalGroup != null)
                {
                    DisposeLayoutGroupItems(horizontalGroup);
                    horizontalGroup.Dispose();
                    horizontalGroup = null;
                }

                if (rootGroup != null)
                {
                    DisposeLayoutGroupItems(rootGroup);
                    rootGroup.Dispose();
                    rootGroup = null;
                }

                if (layoutControl != null)
                {
                    layoutControl.Dispose();
                    layoutControl = null;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"释放布局资源时出错: {ex.Message}");
            }
        }

        /// <summary>
        /// 递归查找控件树里的所有 Module 卡片。
        /// 不能只查一层：Module 挂在 LayoutControlItem 里，外面还包着若干个 LayoutControlGroup。
        /// </summary>
        /// <param name="parent">从哪个控件开始找（传 this 即整页）</param>
        /// <returns>找到的 Module 列表，顺序即控件树顺序</returns>
        private List<Module> GetAllModuleControls(Control parent)
        {
            var list = new List<Module>();

            foreach (Control c in parent.Controls)
            {
                if (c is Module mod)
                {
                    list.Add(mod);
                }
                else if (c.HasChildren)
                {
                    list.AddRange(GetAllModuleControls(c));
                }
            }

            return list;
        }

        /// <summary>
        /// 递归释放一个布局组下的所有项。
        ///
        /// 四类项的处理方式：
        /// · LayoutControlItem：先释放它承载的控件，再释放布局项本身；
        /// · EmptySpaceItem：直接释放；
        /// · 嵌套 LayoutControlGroup：递归后释放；
        /// · 其他 BaseLayoutItem：兜底释放。
        /// 枚举前先 ToArray()，否则边遍历边从集合里删会抛“集合已修改”。
        /// </summary>
        /// <param name="group">要清空的布局组</param>
        private void DisposeLayoutGroupItems(LayoutControlGroup group)
        {
            if (group?.Items == null)
            {
                return;
            }

            var items = group.Items.ToArray();

            foreach (var item in items)
            {
                try
                {
                    if (item is LayoutControlItem layoutItem)
                    {
                        if (layoutItem.Control != null)
                        {
                            // Module 可能已在 DisposeOldModules 里释放过，这里判空避免二次释放
                            if (layoutItem.Control is Module module && !module.IsDisposed)
                            {
                                module.Dispose();
                            }
                            else
                            {
                                layoutItem.Control.Dispose();
                            }
                        }
                        layoutItem.Dispose();
                    }
                    else if (item is EmptySpaceItem emptySpaceItem)
                    {
                        emptySpaceItem.Dispose();
                    }
                    else if (item is LayoutControlGroup subGroup)
                    {
                        DisposeLayoutGroupItems(subGroup);
                        subGroup.Dispose();
                    }
                    else if (item is BaseLayoutItem baseItem)
                    {
                        baseItem.Dispose();
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"释放布局项时出错: {ex.Message}");
                }
            }

            group.Items.Clear();
        }

        /// <summary>
        /// 释放所有 Module 卡片。
        /// 释放前先把 ModuleSendingEnabled 置 false：Module 内部有接收线程/定时器，
        /// 直接 Dispose 可能在回调里访问已释放控件。
        /// </summary>
        private void DisposeOldModules()
        {
            try
            {
                foreach (var module in _modules)
                {
                    try
                    {
                        if (module != null && !module.IsDisposed)
                        {
                            module.ModuleSendingEnabled = false;
                            module.Dispose();
                        }
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"释放模块时出错: {ex.Message}");
                    }
                }

                _modules.Clear();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"DisposeOldModules 出错: {ex.Message}");
            }
        }

        #endregion

        /// <summary>
        /// 克隆一条 CAN 信号定义（浅拷贝到新对象）。
        ///
        /// 为什么必须克隆：同一份 DBC 会被多个通道复用，通道号替换（AX→A1、2X→21）
        /// 只能改副本，改原件会污染后面所有通道。CANID 在这里原样带过来，
        /// 由调用方按通道改写。
        /// </summary>
        /// <param name="original">原始信号定义</param>
        /// <returns>新对象，字段与原件一致</returns>
        private SignalInfo CloneSignal(SignalInfo original)
        {
            return new SignalInfo
            {
                SystemName = original.SystemName,
                Unit = original.Unit,
                StartBit = original.StartBit,
                Length = original.Length,
                ByteOrder = original.ByteOrder,
                Signed = original.Signed,
                Factor = original.Factor,
                Offset = original.Offset,
                MinMax = original.MinMax,
                CANID = original.CANID,          // 注意：CANID 由调用处按通道改写
                ReuseSignals = original.ReuseSignals
            };
        }
        #region 六、模块卡片构建（核心）

        /// <summary>
        /// 按当前设备清单重建整个模块区。这是本页面的核心方法，步骤如下：
        ///
        /// 1. 释放旧的 LayoutControl，重建面板骨架（InitializeUI）；
        /// 2. 统计模块总数，算出模块之间的间隔 gap；
        /// 3. 打开数据库连接（整个循环共用一个连接，避免每台设备都开一次）；
        /// 4. 逐台设备读协议、读信号 → 逐通道切分信号 → 生成 Module → 挂到当前行；
        /// 5. 每行放满 4 个就换行；全部放完后统一设置左边距，让多行左右对齐。
        /// </summary>
        private void AddDynamicUserControls()
        {
            // ---------- 1. 清掉上一次的布局，重建骨架 ----------
            if (layoutControl != null && !layoutControl.IsDisposed)
            {
                this.Controls.Remove(layoutControl);
                layoutControl.Dispose();
                layoutControl = null;
            }

            InitializeUI();

            // ---------- 2. 统计模块数与间隔 ----------
            // 模块数 = 充放电设备的 max(AC,DC) 通道数之和 + 电能表/BMS 各 1 个
            int totalModules = 0;
            foreach (var eq in surequipmentList)
            {
                bool isMeter = eq.DeviceType == "电能表";
                totalModules += isMeter
                    ? 1
                    : Math.Max(Convert.ToByte(eq.ACNumber), Convert.ToByte(eq.DCNumber));
            }

            // 模块少时（≤4 个）把剩余宽度摊成较大的间隔，画面不至于全挤在左边；
            // 模块多时固定 64，保证一行能放下 4 个。
            int gap = totalModules > 0 && totalModules <= 4 ? 256 / totalModules : 64;

            // 第一行自己的左空白项（后面每换一行都会新建一个，见 rowLeftSpaces 注释）
            leftSpaceItem = new EmptySpaceItem
            {
                SizeConstraintsType = SizeConstraintsType.Custom,
                MinSize = new Size(64, ModuleHeight),
                MaxSize = new Size(64, ModuleHeight)
            };
            rowLeftSpaces.Clear();
            rowLeftSpaces.Add(leftSpaceItem);
            horizontalGroup.Add(leftSpaceItem);

            int rowModuleCount = 0;     // 当前行已放入的模块数
            int maxRowModuleCount = 0;  // 所有行里最宽的一行，决定统一左边距

            // ---------- 3. 逐台设备生成模块 ----------
            using (var conn = new SQLiteConnection($"Data Source={dbcPath};Version=3;"))
            {
                conn.Open();

                foreach (var equipment in surequipmentList)
                {
                    // 每次进入设备都重建对时定时器（沿用原逻辑，保证定时器只对应最新清单）
                    CreateDeviceTimers();

                    // 3.1 取该设备绑定的协议文件与协议类型（CAN总线 / MODBUS）
                    long dbcFileId = SQLite_Service.GetDbcFileId(conn, equipment.CommunicationProtocols);
                    protocolType = SQLite_Service.GetProtocolType(conn, dbcFileId);

                    // 3.2 按协议分别读出“全量信号”
                    List<SignalInfo> allCanSignals = new List<SignalInfo>();
                    List<ModbusSignal> allModbusSignals = new List<ModbusSignal>();

                    if (protocolType == "CAN总线")
                    {
                        // CAN：走 Messages / Signals 表。
                        // 跳过 CANID 为空占位（"0x"）的报文，也跳过名字以“调试”开头的报文
                        // （调试报文是给协议页手工下发用的，不上监控界面）。
                        var messages = SQLite_Service.GetMessagesByDbc(conn, dbcFileId);
                        foreach (var message in messages)
                        {
                            if (message.CANID != "0x" && !message.MessageName.StartsWith("调试"))
                            {
                                var signals = SQLite_Service.GetSignalsByMessage(conn, message.MessageID);
                                allCanSignals.AddRange(signals.Where(s => !string.IsNullOrEmpty(s.SystemName)));
                            }
                        }
                    }
                    else if (protocolType == "MODBUS")
                    {
                        // Modbus：独立表，不经过 CAN 报文表
                        allModbusSignals = SQLite_Service.GetModbusSignalsByDbc(conn, dbcFileId);
                    }

                    // 3.3 电能表特例：固定 1 个卡片，AC/DC 地址是 DBNull，不能解析通道号
                    bool isMeter = equipment.DeviceType == "电能表";
                    int maxChannels = isMeter
                        ? 1
                        : Math.Max(Convert.ToByte(equipment.ACNumber), Convert.ToByte(equipment.DCNumber));

                    // 通道号取自地址末位，例如 ACAddress="A1" 取 1；循环里先 ++ 再用，得到 1、2、3…
                    int acnum = isMeter ? 0 : Convert.ToInt32(equipment.ACAddress.Substring(equipment.ACAddress.Length - 1));
                    int dcnum = isMeter ? 0 : Convert.ToInt32(equipment.DCAddress.Substring(equipment.DCAddress.Length - 1));

                    // 3.4 逐通道生成卡片
                    for (int i = 0; i < maxChannels; i++)
                    {
                        List<SignalInfo> channelCanSignals = new List<SignalInfo>();
                        List<ModbusSignal> channelModbusSignals = new List<ModbusSignal>();

                        acnum++;
                        dcnum++;

                        if (protocolType == "CAN总线")
                        {
                            // DBC 里通道相关信号用占位符区分：2X=DC 通道，AX=AC 通道。
                            // 这里把 X 换成实际通道号，同一份 DBC 就能服务多台设备、多个通道。
                            if (i < equipment.DCNumber)
                            {
                                foreach (var signal in allCanSignals)
                                {
                                    if (signal.CANID.Contains("2X"))
                                    {
                                        var newSignal = CloneSignal(signal);
                                        newSignal.CANID = signal.CANID.Replace("2X", "2" + (dcnum - 1));
                                        channelCanSignals.Add(newSignal);
                                    }
                                }
                            }

                            if (i < equipment.ACNumber)
                            {
                                foreach (var signal in allCanSignals)
                                {
                                    if (signal.CANID.Contains("AX"))
                                    {
                                        var newSignal = CloneSignal(signal);
                                        newSignal.CANID = signal.CANID.Replace("AX", "A" + (acnum - 1));
                                        channelCanSignals.Add(newSignal);
                                    }
                                }
                            }

                            // 与通道无关的公共信号（不含 AX / 2X 占位符）每个通道都要有一份
                            foreach (var signal in allCanSignals)
                            {
                                if (!signal.CANID.Contains("AX") && !signal.CANID.Contains("2X"))
                                {
                                    channelCanSignals.Add(CloneSignal(signal));
                                }
                            }
                        }
                        else if (protocolType == "MODBUS")
                        {
                            // Modbus 信号表里没有通道占位符，全量拷贝给当前通道
                            channelModbusSignals = new List<ModbusSignal>(allModbusSignals);
                        }

                        // 3.5 卡片标题：电能表只显示设备名；充放电设备显示“设备名-通道ACx/DCy”
                        string title = BuildModuleTitle(equipment, isMeter, i, acnum, dcnum);

                        // 3.6 创建卡片并登记引用
                        var userControl = new Module(title, equipment, channelCanSignals, channelModbusSignals,
                                                     protocolType, _userPermissions);
                        _modules.Add(userControl);

                        userControl.Margin = new System.Windows.Forms.Padding(0);
                        userControl.MaximumSize = new Size(ModuleWidth, ModuleHeight);
                        userControl.MinimumSize = new Size(ModuleWidth, ModuleHeight);

                        // 3.7 换行判断：本行已放满 ModulesPerRow 个，就先收尾再开新行
                        if (rowModuleCount >= ModulesPerRow)
                        {
                            maxRowModuleCount = Math.Max(maxRowModuleCount, rowModuleCount);
                            rowModuleCount = 0;

                            // 行间竖向间隔 20
                            topSpaceItem = new EmptySpaceItem
                            {
                                SizeConstraintsType = SizeConstraintsType.Custom,
                                MaxSize = new Size(0, 20),
                                MinSize = new Size(0, 20)
                            };
                            rootGroup.Add(topSpaceItem);

                            // 新的一行：空组 + 该行自己的左空白项
                            horizontalGroup = new LayoutControlGroup
                            {
                                GroupBordersVisible = false,
                                TextVisible = false,
                                DefaultLayoutType = LayoutType.Horizontal
                            };
                            rootGroup.Add(horizontalGroup);

                            leftSpaceItem = new EmptySpaceItem
                            {
                                SizeConstraintsType = SizeConstraintsType.Custom,
                                MinSize = new Size(64, ModuleHeight),
                                MaxSize = new Size(64, ModuleHeight)
                            };
                            rowLeftSpaces.Add(leftSpaceItem);
                            horizontalGroup.Add(leftSpaceItem);
                        }

                        // 3.8 把卡片和它后面的间隔放进当前行
                        //     每个卡片配一个独立的间隔项，避免相邻卡片边界重叠
                        middleSpaceItem = new EmptySpaceItem
                        {
                            SizeConstraintsType = SizeConstraintsType.Custom,
                            MinSize = new Size(gap, ModuleHeight),
                            MaxSize = new Size(gap, ModuleHeight)
                        };

                        LayoutControlItem item = new LayoutControlItem
                        {
                            Control = userControl,
                            TextVisible = false,
                            SizeConstraintsType = SizeConstraintsType.Custom,
                            MinSize = new Size(ModuleWidth, ModuleHeight),
                            MaxSize = new Size(ModuleWidth, ModuleHeight),
                            Padding = new DevExpress.XtraLayout.Utils.Padding(0)
                        };

                        horizontalGroup.Add(item);
                        horizontalGroup.Add(middleSpaceItem);
                        rowModuleCount++;
                    }
                }
            }

            // ---------- 4. 收尾：统一左边距，让多行左右对齐 ----------
            // 最后一行的模块数也要计入“最宽行”
            maxRowModuleCount = Math.Max(maxRowModuleCount, rowModuleCount);
            ApplyRowAlignment(maxRowModuleCount, gap);

            layoutControl.BeginUpdate();
            layoutControl.EndUpdate();
        }

        /// <summary>
        /// 拼接模块卡片标题。
        ///
        /// 电能表：只显示设备名（没有 AC/DC 概念）。
        /// 充放电设备：设备名-通道ACx/DCy，三种组合：
        /// · 只有 AC：设备名-通道AC1
        /// · 只有 DC：设备名-通道DC1
        /// · 都有：设备名-通道AC1/DC1
        /// 通道是否需要显示，取决于当前循环下标 i 是否小于该设备对应的通道数。
        /// </summary>
        /// <param name="equipment">所属设备</param>
        /// <param name="isMeter">是否电能表</param>
        /// <param name="i">当前通道下标（从 0 开始）</param>
        /// <param name="acnum">AC 实际通道号（已 ++，从 1 开始）</param>
        /// <param name="dcnum">DC 实际通道号（已 ++，从 1 开始）</param>
        /// <returns>卡片标题</returns>
        private static string BuildModuleTitle(EquipmentModel equipment, bool isMeter, int i, int acnum, int dcnum)
        {
            if (isMeter)
            {
                return equipment.DeviceName;
            }

            string title = $"{equipment.DeviceName}-通道";
            title += i < equipment.ACNumber ? $"AC{acnum}" : "";
            title += i < equipment.ACNumber && i < equipment.DCNumber ? "/" : "";
            title += i < equipment.DCNumber ? $"DC{dcnum}" : "";
            return title;
        }

        /// <summary>
        /// 统一设置所有行的左侧空白宽度，保证多行模块左右对齐。
        ///
        /// 关键点：基准取“最宽的一行”（一般是 4 个模块），而不是所有模块的总宽度。
        /// 原实现按总宽度算，模块一多就算成 0，整组贴到左边、右侧被裁掉，
        /// 且第二行与第一行的起点不一致。
        ///
        /// 计算式：行宽 = n × 400 + (n-1) × 间隔；
        ///         左边距 = (容器宽度 - 行宽) / 2，负数归零。
        /// </summary>
        /// <param name="maxRowModuleCount">单行最多的模块数</param>
        /// <param name="gap">模块之间的间隔</param>
        private void ApplyRowAlignment(int maxRowModuleCount, int gap)
        {
            if (rowLeftSpaces == null || rowLeftSpaces.Count == 0 || maxRowModuleCount <= 0)
            {
                return;
            }

            // 容器宽度：优先用根组实际宽度；首次布局尚未完成时退回 LayoutControl 客户区宽度
            int containerWidth = rootGroup != null && rootGroup.Width > 0
                ? rootGroup.Width
                : (layoutControl != null ? layoutControl.ClientSize.Width : 0);
            if (containerWidth <= 0)
            {
                return;
            }

            int rowWidth = maxRowModuleCount * ModuleWidth
                           + Math.Max(0, maxRowModuleCount - 1) * gap;
            int left = Math.Max(0, (containerWidth - rowWidth) / 2);

            // 所有行用同一个左边距，第二行第一个模块才会落在第一行第一个模块正下方
            foreach (EmptySpaceItem spacer in rowLeftSpaces)
            {
                if (spacer == null)
                {
                    continue;
                }

                spacer.MinSize = new Size(left, ModuleHeight);
                spacer.MaxSize = new Size(left, ModuleHeight);
            }
        }

        #endregion

        #region 七、对外控制与设备对时

        /// <summary>
        /// 统一开/关所有模块的发帧开关。
        /// 进入在线升级等独占操作时由主窗体调用 false，退出时恢复 true。
        /// </summary>
        /// <param name="enabled">true=允许发送，false=暂停发送</param>
        public void SetModuleSendingEnabled(bool enabled)
        {
            _enabled = enabled;

            foreach (var module in _modules)
            {
                module.ModuleSendingEnabled = enabled;
            }
        }

        /// <summary>
        /// 为每个需要周期对时的设备创建 1 秒定时器。
        ///
        /// 跳过规则：
        /// · 电能表：不发 CAN 对时帧；
        /// · RS485-MODBUS / TCP-MODBUS：不是 CAN 通道，无法发；
        /// · DeviceIndex 为空：说明没有分配 CAN 索引。
        /// 定时器以设备对象为 state，回调里直接取设备信息拼帧。
        /// </summary>
        private void CreateDeviceTimers()
        {
            // 先停掉旧定时器，避免同一设备被创建多个周期任务
            foreach (var timer in _deviceTimers.Values)
            {
                timer?.Change(Timeout.Infinite, Timeout.Infinite);
                timer?.Dispose();
            }
            _deviceTimers.Clear();

            foreach (var equipment in surequipmentList)
            {
                if (equipment.DeviceType == "电能表")
                {
                    continue;
                }

                if (equipment.CanType == "RS485-MODBUS" || equipment.CanType == "TCP-MODBUS")
                {
                    continue;
                }

                // DeviceIndex 是 int?，空值跳过（电能表 / 无 CAN 设备没有分配索引）
                if (equipment.DeviceIndex == null)
                {
                    continue;
                }

                // 首次 1 秒后触发，之后每 1 秒一次
                var timer = new System.Threading.Timer(SendDevicePeriodicMessage, equipment, 1000, 1000);
                _deviceTimers[Convert.ToByte(equipment.DeviceIndex.Value)] = timer;
            }
        }

        /// <summary>
        /// 定时器回调：给设备下发 0xADCC 对时帧。
        ///
        /// 帧格式（8 字节）：年(减 2000) / 月 / 日 / 时 / 分 / 秒 / 0 / 0。
        /// 该回调运行在线程池线程上，因此内部不能直接碰界面控件，只调用 CAN 发送接口。
        /// </summary>
        /// <param name="state">设备对象（EquipmentModel）</param>
        private void SendDevicePeriodicMessage(object state)
        {
            // 模块发送被关掉，或当前不是 CAN 协议时，直接跳过（用日志代替弹窗，避免刷屏）
            if (!_enabled || protocolType != "CAN总线")
            {
                return;
            }

            if (state is EquipmentModel equipment)
            {
                byte[] data = new byte[8];
                data[0] = (byte)(int.Parse(DateTime.Now.ToString("yyyy")) - 2000); // 年
                data[1] = (byte)DateTime.Now.Month;                                // 月
                data[2] = (byte)DateTime.Now.Day;                                  // 日
                data[3] = (byte)DateTime.Now.Hour;                                 // 时
                data[4] = (byte)DateTime.Now.Minute;                               // 分
                data[5] = (byte)DateTime.Now.Second;                               // 秒

                CANManager.Instance.SendCommand(
                    equipment.DeviceIndex,
                    equipment.CanIndex,
                    0xADCC,
                    data
                );
            }
        }

        #endregion

        #region 八、析构

        /// <summary>
        /// 释放资源。
        /// 顺序必须是：定时器 → 模块 → 布局 → components，
        /// 因为定时器回调与模块接收线程都还在跑，先释放布局会拿到已销毁的控件。
        /// </summary>
        /// <param name="disposing">true 表示由用户代码显式释放</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                // 1. 停掉所有对时定时器
                foreach (var timer in _deviceTimers.Values)
                {
                    try
                    {
                        timer?.Change(Timeout.Infinite, Timeout.Infinite);
                        timer?.Dispose();
                    }
                    catch
                    {
                        // 关闭阶段忽略释放异常
                    }
                }
                _deviceTimers.Clear();

                // 2. 释放模块
                DisposeOldModules();

                // 3. 释放布局
                DisposeLayoutResources();

                // 4. 释放设计器组件
                components?.Dispose();
            }

            base.Dispose(disposing);
        }

        #endregion
    }
}
