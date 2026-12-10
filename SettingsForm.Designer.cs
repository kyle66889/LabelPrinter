#nullable disable
namespace LabelPrinter;

partial class SettingsForm
{
    private System.ComponentModel.IContainer components = null;

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            components?.Dispose();
        base.Dispose(disposing);
    }

    private void InitializeComponent()
    {
        lblHost = new Label();
        lblMofang = new Label();
        chkMofangEnabled = new CheckBox();
        lblMofangPrinter = new Label();
        cboMofangPrinter = new ComboBox();
        lblMofangUrl = new Label();
        btnMofangTest = new Button();
        chkMofangPrintPreviews = new CheckBox();
        chkMofangRouteA4 = new CheckBox();
        lblMofangA4Printer = new Label();
        cboMofangA4Printer = new ComboBox();
        lblLanguage = new Label();
        cboLanguage = new ComboBox();
        tlpFormats = new TableLayoutPanel();
        chkRunAtStartup = new CheckBox();
        chkAllowLan = new CheckBox();
        btnSave = new Button();
        tabLog = new TabControl();
        tabRunLog = new TabPage();
        tabFailures = new TabPage();
        txtLog = new TextBox();
        pnlFailureToolbar = new Panel();
        chkSelectAllFailures = new CheckBox();
        lvFailures = new ListView();
        btnSelfCheck = new Button();
        tabSelfCheck = new TabPage();
        txtSelfCheck = new TextBox();
        pnlSelfCheckToolbar = new Panel();
        toolTip = new ToolTip();
        SuspendLayout();
        //
        // lblHost
        //
        lblHost.AutoSize = true;
        lblHost.Location = new Point(16, 16);
        lblHost.Font = new Font("Segoe UI", 9F, FontStyle.Bold);
        lblHost.Text = "本机地址: ...";
        //
        // 魔方兼容 row (replaces the removed RMA WebSocket client row). X positions are
        // re-flowed in SettingsForm.LayoutMofangRow() whenever the language changes.
        //
        lblMofang.AutoSize = true;
        lblMofang.Location = new Point(16, 46);
        lblMofang.Text = "魔方兼容:";
        chkMofangEnabled.AutoSize = true;
        chkMofangEnabled.Location = new Point(110, 44);
        chkMofangEnabled.Text = "启用";
        lblMofangPrinter.AutoSize = true;
        lblMofangPrinter.Location = new Point(180, 46);
        lblMofangPrinter.Text = "打印机:";
        cboMofangPrinter.DropDownStyle = ComboBoxStyle.DropDownList;
        cboMofangPrinter.Location = new Point(240, 42);
        cboMofangPrinter.Size = new Size(260, 23);
        cboMofangPrinter.DropDownWidth = 320;
        lblMofangUrl.AutoSize = true;
        lblMofangUrl.ForeColor = SystemColors.GrayText;
        lblMofangUrl.Location = new Point(510, 46);
        lblMofangUrl.Text = "ws://localhost:13528";
        btnMofangTest.AutoSize = false;
        btnMofangTest.Font = new Font("Segoe UI", 8F);
        btnMofangTest.Location = new Point(680, 40);
        btnMofangTest.Size = new Size(72, 26);
        btnMofangTest.Padding = new Padding(8, 0, 8, 0);
        btnMofangTest.UseVisualStyleBackColor = true;
        btnMofangTest.Text = "测试";
        btnMofangTest.Click += BtnMofangTest_Click;
        chkMofangPrintPreviews.AutoSize = true;
        chkMofangPrintPreviews.Location = new Point(762, 44);
        chkMofangPrintPreviews.Text = "预览直接打印";
        //
        // 魔方 A4 routing row (re-flowed in LayoutMofangRow)
        //
        chkMofangRouteA4.AutoSize = true;
        chkMofangRouteA4.Location = new Point(110, 74);
        chkMofangRouteA4.Text = "A4 单据单独分流";
        chkMofangRouteA4.CheckedChanged += (_, _) => UpdateMofangA4Enabled();
        lblMofangA4Printer.AutoSize = true;
        lblMofangA4Printer.Location = new Point(250, 76);
        lblMofangA4Printer.Text = "A4 打印机:";
        cboMofangA4Printer.DropDownStyle = ComboBoxStyle.DropDownList;
        cboMofangA4Printer.Location = new Point(320, 72);
        cboMofangA4Printer.Size = new Size(260, 23);
        cboMofangA4Printer.DropDownWidth = 320;
        //
        // lblLanguage
        //
        lblLanguage.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        lblLanguage.AutoSize = true;
        lblLanguage.Location = new Point(720, 16);
        lblLanguage.Text = "Language";
        //
        // cboLanguage
        //
        cboLanguage.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        cboLanguage.DropDownStyle = ComboBoxStyle.DropDownList;
        cboLanguage.Location = new Point(764, 13);
        cboLanguage.Size = new Size(92, 23);
        cboLanguage.Items.AddRange(new object[] { "中文", "English" });
        //
        // btnSelfCheck — gear at the top-right corner; runs the MZL compatibility self-check
        //
        btnSelfCheck.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        btnSelfCheck.Location = new Point(864, 11);
        btnSelfCheck.Size = new Size(28, 27);
        btnSelfCheck.Font = new Font("Segoe UI Symbol", 12F);
        btnSelfCheck.Text = "⚙";
        btnSelfCheck.TextAlign = ContentAlignment.MiddleCenter;
        btnSelfCheck.Padding = Padding.Empty;
        btnSelfCheck.UseVisualStyleBackColor = true;
        btnSelfCheck.Click += BtnSelfCheck_Click;
        //
        // tlpFormats
        //
        tlpFormats.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        tlpFormats.Location = new Point(16, 106);
        tlpFormats.Size = new Size(876, 140);
        tlpFormats.ColumnCount = 9;
        tlpFormats.RowCount = 1;
        tlpFormats.AutoSize = false;
        tlpFormats.GrowStyle = TableLayoutPanelGrowStyle.FixedSize;
        tlpFormats.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 70F));    // default radio (fits "Default" in English)
        tlpFormats.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 85F));    // size (also holds "MZL Support" on the Lodop-compat row)
        tlpFormats.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 230F));   // call URL
        tlpFormats.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 155F));   // printer
        tlpFormats.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 62F));    // type
        tlpFormats.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100F));   // port
        tlpFormats.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 55F));    // enabled
        tlpFormats.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100F));   // test
        tlpFormats.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));    // spacer (absorbs extra width)
        //
        // chkRunAtStartup
        //
        chkRunAtStartup.AutoSize = true;
        chkRunAtStartup.Location = new Point(16, 260);
        chkRunAtStartup.Text = "开机自启";
        //
        // chkAllowLan — own row so English text never covers Save
        //
        chkAllowLan.AutoSize = true;
        chkAllowLan.Location = new Point(16, 286);
        chkAllowLan.Text = "允许局域网访问 (需管理员)";
        //
        // btnSave
        //
        btnSave.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        btnSave.AutoSize = true;
        btnSave.Location = new Point(760, 254);
        btnSave.MinimumSize = new Size(120, 28);
        btnSave.Padding = new Padding(8, 0, 8, 0);
        btnSave.Text = "保存并应用";
        btnSave.Click += BtnSave_Click;
        //
        // tabLog
        //
        tabLog.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        tabLog.Location = new Point(16, 316);
        tabLog.Size = new Size(876, 162);
        tabLog.Controls.Add(tabRunLog);
        tabLog.Controls.Add(tabFailures);
        tabLog.Controls.Add(tabSelfCheck);
        //
        // tabSelfCheck
        //
        tabSelfCheck.Text = "自检日志";
        // Fill must be added BEFORE Top (same rule as tabFailures) so the log sits under the toolbar.
        tabSelfCheck.Controls.Add(txtSelfCheck);
        tabSelfCheck.Controls.Add(pnlSelfCheckToolbar);
        //
        // pnlSelfCheckToolbar — the "allow browser" button is built in code (BuildSelfCheckToolbar)
        //
        pnlSelfCheckToolbar.Dock = DockStyle.Top;
        pnlSelfCheckToolbar.Height = 40;
        pnlSelfCheckToolbar.Padding = new Padding(6, 0, 8, 0);
        //
        // txtSelfCheck
        //
        txtSelfCheck.Dock = DockStyle.Fill;
        txtSelfCheck.Font = new Font("Consolas", 9F);
        txtSelfCheck.Multiline = true;
        txtSelfCheck.ReadOnly = true;
        txtSelfCheck.ScrollBars = ScrollBars.Vertical;
        //
        // tabRunLog
        //
        tabRunLog.Text = "运行日志";
        tabRunLog.Controls.Add(txtLog);
        //
        // tabFailures — Dock order matters: Fill must be added BEFORE Top so the
        // layout engine shrinks the list under the toolbar. Adding Top first then Fill
        // makes Fill claim the whole page; the 36px toolbar then covers the column
        // headers and the first row — with one failure the list looks completely empty
        // while the tab title still shows "(1)".
        tabFailures.Text = "失败日志";
        tabFailures.Controls.Add(lvFailures);
        tabFailures.Controls.Add(pnlFailureToolbar);
        //
        // txtLog
        //
        txtLog.Dock = DockStyle.Fill;
        txtLog.Font = new Font("Consolas", 9F);
        txtLog.Multiline = true;
        txtLog.ReadOnly = true;
        txtLog.ScrollBars = ScrollBars.Vertical;
        //
        // pnlFailureToolbar
        //
        pnlFailureToolbar.Dock = DockStyle.Top;
        pnlFailureToolbar.Height = 40;
        pnlFailureToolbar.Padding = new Padding(6, 0, 8, 0);
        pnlFailureToolbar.Controls.Add(chkSelectAllFailures);
        // btnRetryFailed / btnClearFailed / cboFailureFilter are built in SettingsForm.cs
        // (LoadUi) — see BuildRetryFailedButton() / LayoutFailureToolbar().
        //
        // chkSelectAllFailures
        //
        chkSelectAllFailures.AutoSize = true;
        chkSelectAllFailures.Anchor = AnchorStyles.Top | AnchorStyles.Left;
        chkSelectAllFailures.Location = new Point(6, 10);
        chkSelectAllFailures.Text = "全选";
        chkSelectAllFailures.CheckedChanged += ChkSelectAllFailures_CheckedChanged;
        //
        // lvFailures
        //
        lvFailures.Dock = DockStyle.Fill;
        lvFailures.Font = new Font("Consolas", 9F);
        lvFailures.View = View.Details;
        lvFailures.FullRowSelect = true;
        lvFailures.CheckBoxes = true;
        lvFailures.HideSelection = false;
        lvFailures.Columns.Add("时间", 130);
        lvFailures.Columns.Add("原因", 120);
        lvFailures.Columns.Add("文件", 260);
        lvFailures.Columns.Add("详情", 320);
        //
        // SettingsForm
        //
        AutoScaleDimensions = new SizeF(7F, 15F);
        AutoScaleMode = AutoScaleMode.Font;
        ClientSize = new Size(908, 536);
        Controls.Add(tabLog);
        Controls.Add(btnSave);
        Controls.Add(chkAllowLan);
        Controls.Add(chkRunAtStartup);
        Controls.Add(tlpFormats);
        Controls.Add(btnSelfCheck);
        Controls.Add(cboLanguage);
        Controls.Add(lblLanguage);
        Controls.Add(cboMofangA4Printer);
        Controls.Add(lblMofangA4Printer);
        Controls.Add(chkMofangRouteA4);
        Controls.Add(btnMofangTest);
        Controls.Add(chkMofangPrintPreviews);
        Controls.Add(lblMofangUrl);
        Controls.Add(cboMofangPrinter);
        Controls.Add(lblMofangPrinter);
        Controls.Add(chkMofangEnabled);
        Controls.Add(lblMofang);
        Controls.Add(lblHost);
        MinimumSize = new Size(900, 560);
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Name = "SettingsForm";
        StartPosition = FormStartPosition.CenterScreen;
        Text = "Label Printer Service - 设置  v1.1.6";
        FormClosing += SettingsForm_FormClosing;
        ResumeLayout(false);
        PerformLayout();
    }

    private Label lblHost;
    private Label lblMofang;
    private CheckBox chkMofangEnabled;
    private Label lblMofangPrinter;
    private ComboBox cboMofangPrinter;
    private Label lblMofangUrl;
    private Button btnMofangTest;
    private CheckBox chkMofangPrintPreviews;
    private CheckBox chkMofangRouteA4;
    private Label lblMofangA4Printer;
    private ComboBox cboMofangA4Printer;
    private Label lblLanguage;
    private ComboBox cboLanguage;
    private TableLayoutPanel tlpFormats;
    private CheckBox chkRunAtStartup;
    private CheckBox chkAllowLan;
    private Button btnSave;
    private TabControl tabLog;
    private TabPage tabRunLog;
    private TabPage tabFailures;
    private TextBox txtLog;
    private Panel pnlFailureToolbar;
    private CheckBox chkSelectAllFailures;
    private ListView lvFailures;
    private Button btnSelfCheck;
    private TabPage tabSelfCheck;
    private TextBox txtSelfCheck;
    private Panel pnlSelfCheckToolbar;
    private ToolTip toolTip;
}
