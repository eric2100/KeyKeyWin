using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace KeyKeyPreferences
{
    public sealed class PreferencesForm : SimulatedTestAwareForm
    {
        private readonly string _userDir;
        private readonly string _systemDbPath;
        private readonly string _userPhraseDbPath;

        private PlistDocument _generalDoc;
        private PlistDocument _cantoneseDoc;
        private PlistDocument _smartDoc;
        private PlistDocument _tradDoc;
        private PlistDocument _cjDoc;
        private PlistDocument _simplexDoc;
        private readonly Dictionary<string, PlistDocument> _genericDocs = new Dictionary<string, PlistDocument>(StringComparer.Ordinal);
        private List<CinTableInfo> _installedGenericCins = new List<CinTableInfo>();
        private readonly List<Bitmap> _toolbarIcons = new List<Bitmap>();
        private readonly List<int> _toolbarIconIds = new List<int>();
        private readonly List<ToolbarTabButton> _toolbarButtons = new List<ToolbarTabButton>();
        private readonly List<Panel> _pages = new List<Panel>();
        private KeyKeyToolbarPanel _toolbarStrip;
        private Panel _pageHost;
        private Panel _activePage;
        private Icon _appIcon;
        private Bitmap _aboutEmblem;

        private Panel _tabGeneral;
        private Panel _tabCantonese;
        private Panel _tabPhonetic;
        private Panel _tabCangjieSimplex;
        private Panel _tabGeneric;
        private Panel _tabAppearance;
        private Panel _tabPhrases;
        private Panel _tabSnippets;
        private Panel _tabAbout;

        private Button _btnOk;
        private Button _btnCancel;
        private Button _btnApply;
        private bool _isDirty;
        private bool _suppressDirty;

        // General controls
        private CheckedListBox _chkModules;
        private readonly List<string> _moduleListIds = new List<string>();
        private ComboBox _cmbPrimaryIm;
        private ComboBox _cmbInitialMode;
        private CheckBox _chkShiftToggle;
        private CheckBox _chkCapsLockAlpha;
        private CheckBox _chkCtrlBackslash;
        private CheckBox _chkSimplified;
        private ComboBox _cmbOneKeyTrigger;
        private ComboBox _cmbSimpToggleKey;
        private ComboBox _cmbRepeatCommitKey;
        private ComboBox _cmbReverseLookup;
        private ComboBox _cmbUiLang;
        private CheckBox _chkAssociatedPhrase;
        private bool _populatingModules;

        // Cantonese controls
        private ComboBox _cmbCantoScheme;
        private CheckBox _chkCantoFuzzy;
        private CheckBox _chkCantoAbbrev;
        private ComboBox _cmbCantoSelKeys;
        private ComboBox _cmbCantoSpaceMode;
        private NumericUpDown _numCantoBufferSize;
        private CheckBox _chkCantoDynamicFreq;
        private CheckBox _chkCantoNumericTones;
        private CheckBox _chkCantoEscClears;
        private CheckBox _chkCantoShiftUppercase;
        private CheckBox _chkCantoMoveCursor;

        // Phonetic controls
        private ComboBox _cmbBpmfLayout;
        private ComboBox _cmbTradBpmfLayout;
        private ComboBox _cmbSelKeys;
        private NumericUpDown _numBufferSize;
        private CheckBox _chkSpaceShowsCand;
        private CheckBox _chkEscClears;
        private CheckBox _chkShiftUppercase;
        private CheckBox _chkMoveCursor;
        private CheckBox _chkBopomofoCorrection;
        private CheckBox _chkTradAllowNonBig5;

        // Cangjie & Simplex controls
        private ComboBox _cmbCjGeneration;
        private GroupBox _grpCj;
        private GroupBox _grpSimplex;
        private string _activeCjModuleId = "Generic-cj5-hk-cin";
        private string _activeSimplexModuleId = "Generic-simplex5-hk-cin";
        private CheckBox _chkCjCommitAtMax;
        private CheckBox _chkCjDynamicFreq;
        private CheckBox _chkCjAutoCompose;
        private CheckBox _chkCjClearOnError;
        private CheckBox _chkCjWildcard;
        private ComboBox _cmbCjPunctStyle;
        private CheckBox _chkCjAllowNonBig5;
        private CheckBox _chkSimplexDynamicFreq;
        private CheckBox _chkSimplexSpaceFirst;
        private CheckBox _chkSimplexAutoCompose;
        private CheckBox _chkSimplexClearOnError;
        private CheckBox _chkSimplexAllowNonBig5;
        private bool _loadingCjSimplex;

        // Generic tab controls (Screenshot 2)
        private ListBox _lstGenericModules;
        private Button _btnGenericImport;
        private Button _btnGenericRemove;
        private Label _lblGenericTitle;
        private Label _lblGenericSubtitle;
        private GroupBox _grpGenBasic;
        private NumericUpDown _numGenMaxLen;
        private GroupBox _grpGenTyping;
        private CheckBox _chkGenCommitAtMax;
        private CheckBox _chkGenDynamicFreq;
        private CheckBox _chkGenClearOnError;
        private CheckBox _chkGenAutoCompose;
        private CheckBox _chkGenSpaceFirst;
        private GroupBox _grpGenWildcard;
        private TextBox _txtGenMatchOne;
        private TextBox _txtGenMatchMore;
        private string _activeGenericModuleId;
        private bool _loadingGenericPane;

        // Appearance controls
        private ComboBox _cmbCandOrientation;
        private ComboBox _cmbTheme;
        private NumericUpDown _numFontSize;
        private ComboBox _cmbHighlightColor;
        private ComboBox _cmbCandBgColor;
        private ComboBox _cmbCandTextColor;
        private CheckBox _chkShowFloatingBar;
        private CheckBox _chkTransparentBar;
        private CheckBox _chkFloatingInputBuffer;
        private CheckBox _chkKeyboardFollowCursor;
        private CheckBox _chkShowNotify;
        private CheckBox _chkPlayErrorSound;
        private CandidatePreviewPanel _previewPanel;
        private TextBox _txtLiveSandbox;

        // Phrase editor controls
        private DataGridView _phraseGrid;
        private Label _lblPhraseStatus;
        private Label _lblPhraseCount;
        private TextBox _txtPhraseFilter;
        private TextBox _txtNewPhrase;
        private TextBox _txtNewReading;
        private ComboBox _cmbPhraseReadingMode;
        private bool _autoFillingReading;
        private bool _userEditedReading;
        private string _autoFilledCantoScheme;

        // Custom symbols & canned snippets controls
        private List<CannedCategoryEntry> _userCannedCategories = new List<CannedCategoryEntry>();
        private readonly List<CannedCategoryEntry> _builtInCannedCategories = new List<CannedCategoryEntry>();
        private ListBox _lstSnippetCategories;
        private TextBox _txtNewSnippetCategory;
        private CheckBox _chkSnippetButtonGrid;
        private Button _btnSnippetRemCat;
        private ListBox _lstSnippetItems;
        private TextBox _txtNewSnippetItem;
        private Button _btnSnippetAddItem;
        private Button _btnSnippetDelItem;
        private Button _btnSnippetUpItem;
        private Button _btnSnippetDnItem;
        private bool _loadingSnippetPane;
        private bool _userCannedDirty;
        private bool _phraseGridLoaded;
        private bool _builtInSnippetsLoaded;
        private bool _snippetsListPopulated;
        private List<Control> _activeLayoutBatch;

        private string _lang;
        private readonly float? _testDpiScale;
        private readonly WinFormsDpiHelper.DpiFontBag _fonts = new WinFormsDpiHelper.DpiFontBag();
        private float _dpiScale = 1.0f;
        private PictureBox _picAboutEmblem;
        private LinkLabel _lnkAuthorCredit;
        private GroupBox _grpUpdate;
        private Label _lblUpdateStatus;
        private ProgressBar _prgUpdate;
        private Button _btnCheckUpdate;
        private Button _btnInstallUpdate;
        private Button _btnReleaseNotes;
        private CancellationTokenSource _updateCts;
        private UpdateCheckResult _pendingUpdate;
        private bool _updateBusy;
        private bool _autoCheckUpdatesOnShow;
        internal Action OnUpdateCheckTriggeredForTest;

        internal sealed class PhraseRowKey
        {
            public readonly string Phrase;
            public readonly string Reading;

            public PhraseRowKey(string phrase, string reading)
            {
                Phrase = phrase;
                Reading = reading;
            }
        }

        private sealed class ModuleListItem
        {
            public readonly string Id;
            public readonly string DisplayName;

            public ModuleListItem(string id, string displayName)
            {
                Id = id;
                DisplayName = displayName;
            }

            public override string ToString()
            {
                return DisplayName;
            }
        }

        public PreferencesForm(string userDir, string systemDbPath, bool openPhrasesTab = false, string forceLanguage = null, bool openGenericTab = false, float? testDpiScale = null, bool openSnippetsTab = false, bool openUpdateTab = false)
            : base(testDpiScale.HasValue)
        {
            _userDir = userDir;
            _systemDbPath = systemDbPath;
            _userPhraseDbPath = Path.Combine(_userDir, "OVIMMandarinPackage", "SmartMandarinUserData.db");
            _testDpiScale = testDpiScale;
            _autoCheckUpdatesOnShow = openUpdateTab && !testDpiScale.HasValue;

            LoadAllDocs();
            _lang = NormalizeUiLanguage(!string.IsNullOrEmpty(forceLanguage)
                ? forceLanguage
                : _generalDoc.GetString("UiLanguage", "zh-HK"));

            _activeLayoutBatch = new List<Control>();
            SuspendBox(this);
            try
            {
                InitializeUi();
                PopulateControls();
                WireDirtyHandlers();
                ClearDirty();

                if (openUpdateTab && _tabAbout != null)
                {
                    SelectPage(_tabAbout);
                }
                else if (openSnippetsTab && _tabSnippets != null)
                {
                    SelectPage(_tabSnippets);
                }
                else if (openGenericTab && _tabGeneric != null)
                {
                    SelectPage(_tabGeneric);
                }
                else if (openPhrasesTab && _tabPhrases != null)
                {
                    SelectPage(_tabPhrases);
                }
                else
                {
                    SelectPage(_tabGeneral);
                }
            }
            finally
            {
                WinFormsDpiHelper.ResumeSuspendedContainers(_activeLayoutBatch, false);
                _activeLayoutBatch = null;
            }
        }

        private T SuspendBox<T>(T ctrl) where T : Control
        {
            if (ctrl != null && _activeLayoutBatch != null && !ctrl.IsDisposed)
            {
                ctrl.SuspendLayout();
                _activeLayoutBatch.Add(ctrl);
            }
            return ctrl;
        }

        private int S(int px96) { return WinFormsDpiHelper.Scale(px96, _dpiScale); }
        private Size SSize(int w96, int h96) { return WinFormsDpiHelper.ScaleSize(w96, h96, _dpiScale); }
        private Padding SPad(int l, int t, int r, int b) { return WinFormsDpiHelper.ScalePadding(l, t, r, b, _dpiScale); }
        private Padding SPad(int all) { return WinFormsDpiHelper.ScalePadding(all, _dpiScale); }
        private Font F(float sizePt, FontStyle style = FontStyle.Regular) { return _fonts.Create("Microsoft JhengHei UI", sizePt, _dpiScale, style); }

        private void EnsureAboutEmblemLoaded()
        {
            if (_picAboutEmblem != null && !_picAboutEmblem.IsDisposed && _aboutEmblem == null)
            {
                _aboutEmblem = RenderKeyKeyEmblemBitmap(Math.Max(48, S(64)));
                _picAboutEmblem.Image = _aboutEmblem;
            }
        }

        private void RefreshDpiBitmaps()
        {
            int iconPx = Math.Max(32, Math.Min(64, S(32)));
            for (int i = 0; i < _toolbarButtons.Count && i < _toolbarIcons.Count; ++i)
            {
                int iconKind = (i < _toolbarIconIds.Count) ? _toolbarIconIds[i] : i;
                Bitmap nextIco = RenderToolbarIcon(iconKind, iconPx);
                Bitmap prevIco = _toolbarIcons[i];
                _toolbarIcons[i] = nextIco;
                _toolbarButtons[i].SetIcon(nextIco);
                if (prevIco != null) prevIco.Dispose();
            }
            if (_picAboutEmblem != null && !_picAboutEmblem.IsDisposed)
            {
                _picAboutEmblem.Size = SSize(64, 64);
                if (_aboutEmblem != null || ReferenceEquals(_activePage, _tabAbout))
                {
                    Bitmap nextEmblem = RenderKeyKeyEmblemBitmap(Math.Max(48, S(64)));
                    Bitmap prevEmblem = _aboutEmblem;
                    _aboutEmblem = nextEmblem;
                    _picAboutEmblem.Image = nextEmblem;
                    if (prevEmblem != null) prevEmblem.Dispose();
                }
            }
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            if (_testDpiScale.HasValue) return;
            WinFormsDpiHelper.HandleFormDpiChanged(this, e, ref _dpiScale, _fonts, 840, 620, () =>
            {
                RefreshDpiBitmaps();
                FitAllComboBoxes();
                FitModuleListExactRows();
                if (_previewPanel != null) _previewPanel.Invalidate();
            });
        }

        protected override void SetVisibleCore(bool value)
        {
            if (value && !Visible && !IsDisposed && !Disposing && _activeLayoutBatch == null)
            {
                var showBatch = new List<Control>(32);
                WinFormsDpiHelper.SuspendContainerTree(this, showBatch, c =>
                {
                    Panel asPanel = c as Panel;
                    return asPanel != null && _pages.Contains(asPanel) && !ReferenceEquals(asPanel, _activePage);
                });
                try
                {
                    base.SetVisibleCore(value);
                }
                finally
                {
                    WinFormsDpiHelper.ResumeSuspendedContainers(showBatch, false);
                }
                PerformLayout();
                if (_activePage != null && !_activePage.IsDisposed)
                {
                    _activePage.PerformLayout();
                }
                if (ReferenceEquals(_activePage, _tabPhrases) && _phraseGrid != null && !_phraseGrid.IsDisposed)
                {
                    _phraseGrid.PerformLayout();
                }
                return;
            }
            base.SetVisibleCore(value);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { Program.SetPropW(Handle, Program.WindowPropTag, new IntPtr(1)); } catch { }
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            try { Program.RemovePropW(Handle, Program.WindowPropTag); } catch { }
            base.OnHandleDestroyed(e);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Program.WM_COPYDATA)
            {
                try
                {
                    if (!IsDisposed && !Disposing && IsHandleCreated)
                    {
                        var cds = (Program.COPYDATASTRUCT)Marshal.PtrToStructure(m.LParam, typeof(Program.COPYDATASTRUCT));
                        if (cds.dwData == Program.IpcMagic && cds.cbData > 0 && cds.cbData <= 65536 && cds.lpData != IntPtr.Zero)
                        {
                            byte[] buf = new byte[cds.cbData];
                            Marshal.Copy(cds.lpData, buf, 0, cds.cbData);
                            string cmd = Encoding.UTF8.GetString(buf);
                            BeginInvoke((Action)(() => HandleIpcCommand(cmd)));
                            m.Result = new IntPtr(1);
                            return;
                        }
                    }
                }
                catch
                {
                }
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }

        private void HandleIpcCommand(string cmd)
        {
            if (IsDisposed || Disposing || !IsHandleCreated) return;
            if (WindowState == FormWindowState.Minimized)
            {
                WindowState = FormWindowState.Normal;
            }
            Activate();
            if (string.IsNullOrEmpty(cmd)) return;
            if (string.Equals(cmd, "OPEN:PHRASES", StringComparison.Ordinal))
            {
                bool alreadyLoaded = _phraseGridLoaded;
                SelectPage(_tabPhrases);
                if (alreadyLoaded)
                {
                    RefreshPhraseGrid();
                }
            }
            else if (string.Equals(cmd, "OPEN:GENERIC", StringComparison.Ordinal))
            {
                SelectPage(_tabGeneric);
            }
            else if (string.Equals(cmd, "OPEN:SNIPPETS", StringComparison.Ordinal))
            {
                SelectPage(_tabSnippets);
            }
            else if (string.Equals(cmd, "OPEN:UPDATE", StringComparison.Ordinal))
            {
                SelectPage(_tabAbout);
                TriggerUserUpdateCheck();
            }
            else if (cmd.StartsWith("IMPORT_CIN:", StringComparison.Ordinal))
            {
                string cinPath = cmd.Substring("IMPORT_CIN:".Length);
                if (!string.IsNullOrEmpty(cinPath) && File.Exists(cinPath))
                {
                    bool wasDirtyBeforeCin = _isDirty;
                    CinTableInfo imported;
                    if (CinHelper.InstallCinInteractive(this, _userDir, cinPath, _lang, false, out imported) && imported != null)
                    {
                        ApplyCinInventoryRefreshPreservingDirty(imported.ModuleId, new[] { imported.ModuleId }, wasDirtyBeforeCin, true);
                    }
                }
            }
            else if (string.Equals(cmd, "OPEN:GENERAL", StringComparison.Ordinal))
            {
                SelectPage(_tabGeneral);
            }
        }

        private static Control GetDeepestActiveControl(ContainerControl container)
        {
            Control cur = container != null ? container.ActiveControl : null;
            while (cur is IContainerControl)
            {
                Control inner = ((IContainerControl)cur).ActiveControl;
                if (inner == null || inner == cur) break;
                cur = inner;
            }
            return cur;
        }

        private bool HandleInlineEnterOnControl(Control focused)
        {
            if (focused == null) return false;
            if (focused == _txtNewPhrase)
            {
                if (!string.IsNullOrWhiteSpace(_txtNewReading.Text))
                {
                    AddUserPhrase();
                }
                else
                {
                    _txtNewReading.Focus();
                }
                return true;
            }
            if (focused == _txtNewReading)
            {
                AddUserPhrase();
                return true;
            }
            if (focused == _txtPhraseFilter)
            {
                RefreshPhraseGrid();
                return true;
            }
            if (focused == _txtNewSnippetCategory)
            {
                AddSnippetCategory();
                return true;
            }
            if (focused == _txtNewSnippetItem)
            {
                AddSnippetItem();
                return true;
            }
            return false;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Enter && HandleInlineEnterOnControl(GetDeepestActiveControl(this)))
            {
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private static string NormalizeUiLanguage(string raw)
        {
            return WinFormsDpiHelper.NormalizeUiLanguage(raw);
        }

        private string T(string zhHk, string zhCn, string en)
        {
            if (_lang == "en") return en;
            if (_lang == "zh-CN") return zhCn;
            return zhHk;
        }

        private List<CinTableInfo> GetAllConfigurableGenericModules()
        {
            var list = new List<CinTableInfo>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<CinTableInfo> builtIns = CinHelper.GetBuiltInGenericModules();
            for (int i = 0; i < builtIns.Count; ++i)
            {
                if (seen.Add(builtIns[i].ModuleId))
                {
                    list.Add(builtIns[i]);
                }
            }
            for (int i = 0; i < _installedGenericCins.Count; ++i)
            {
                if (seen.Add(_installedGenericCins[i].ModuleId))
                {
                    list.Add(_installedGenericCins[i]);
                }
            }
            return list;
        }

        private void LoadAllDocs()
        {
            _generalDoc = PlistStore.Load(PlistStore.PathForModule(_userDir));
            _cantoneseDoc = PlistStore.Load(PlistStore.PathForModule(_userDir, "SmartCantonese"));
            _smartDoc = PlistStore.Load(PlistStore.PathForModule(_userDir, "SmartMandarin"));
            _tradDoc = PlistStore.Load(PlistStore.PathForModule(_userDir, "TraditionalMandarin"));

            _installedGenericCins = CinHelper.DiscoverInstalledGenericCins(_userDir);
            _genericDocs.Clear();
            List<CinTableInfo> allGeneric = GetAllConfigurableGenericModules();
            for (int i = 0; i < allGeneric.Count; ++i)
            {
                string id = allGeneric[i].ModuleId;
                _genericDocs[id] = CinHelper.LoadOrCreateDefaultGenericPlist(_userDir, id);
            }
            string cjKey = (!string.IsNullOrEmpty(_activeCjModuleId) && _genericDocs.ContainsKey(_activeCjModuleId))
                ? _activeCjModuleId
                : "Generic-cj5-hk-cin";
            string simKey = (!string.IsNullOrEmpty(_activeSimplexModuleId) && _genericDocs.ContainsKey(_activeSimplexModuleId))
                ? _activeSimplexModuleId
                : "Generic-simplex5-hk-cin";
            _cjDoc = _genericDocs[cjKey];
            _simplexDoc = _genericDocs[simKey];
            _userCannedCategories = PlistStore.LoadUserCannedCategories(_userDir);
            _userCannedDirty = false;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (_autoCheckUpdatesOnShow)
            {
                _autoCheckUpdatesOnShow = false;
                BeginInvoke((Action)(() =>
                {
                    if (!IsDisposed && !Disposing)
                    {
                        TriggerUserUpdateCheck();
                    }
                }));
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            AbortAndDetachUpdateOperation();
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                AbortAndDetachUpdateOperation();
            }
            base.Dispose(disposing);
            if (disposing)
            {
                for (int i = 0; i < _toolbarIcons.Count; ++i)
                {
                    if (_toolbarIcons[i] != null)
                    {
                        _toolbarIcons[i].Dispose();
                    }
                }
                _toolbarIcons.Clear();
                if (_aboutEmblem != null)
                {
                    _aboutEmblem.Dispose();
                    _aboutEmblem = null;
                }
                if (_appIcon != null)
                {
                    _appIcon.Dispose();
                    _appIcon = null;
                }
                _fonts.Dispose();
            }
        }

        private static void EnableDoubleBuffering(Control ctrl)
        {
            if (ctrl == null) return;
            try
            {
                PropertyInfo prop = typeof(Control).GetProperty("DoubleBuffered", BindingFlags.Instance | BindingFlags.NonPublic);
                if (prop != null) prop.SetValue(ctrl, true, null);
            }
            catch
            {
            }
        }

        private static GraphicsPath CreateRoundedPath(RectangleF r, float radius)
        {
            float d = Math.Min(radius * 2f, Math.Min(r.Width, r.Height));
            var path = new GraphicsPath();
            if (d <= 0.5f)
            {
                path.AddRectangle(r);
                return path;
            }
            path.AddArc(r.Left, r.Top, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private static Icon TryExtractAppIcon()
        {
            return WinFormsDpiHelper.LoadAppIcon(typeof(PreferencesForm).Assembly);
        }

        private float GetDpiScale()
        {
            return WinFormsDpiHelper.GetDpiScale(this, _testDpiScale);
        }

        private static Bitmap RenderKeyKeyEmblemBitmap(int px)
        {
            var bmp = new Bitmap(px, px, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);

                float s = px;
                var baseRect = new RectangleF(s * 0.05f, s * 0.05f, s * 0.90f, s * 0.90f);
                using (GraphicsPath bp = CreateRoundedPath(baseRect, s * 0.20f))
                using (var br = new LinearGradientBrush(
                    new PointF(baseRect.Left, baseRect.Top), new PointF(baseRect.Left, baseRect.Bottom),
                    Color.FromArgb(118, 52, 178), Color.FromArgb(67, 26, 114)))
                {
                    g.FillPath(br, bp);
                    using (var pen = new Pen(Color.FromArgb(52, 20, 90), Math.Max(1f, s * 0.025f)))
                        g.DrawPath(pen, bp);
                }

                var topRect = new RectangleF(s * 0.14f, s * 0.11f, s * 0.72f, s * 0.69f);
                using (GraphicsPath tp = CreateRoundedPath(topRect, s * 0.14f))
                using (var br = new LinearGradientBrush(
                    new PointF(topRect.Left, topRect.Top), new PointF(topRect.Left, topRect.Bottom),
                    Color.White, Color.FromArgb(236, 232, 246)))
                {
                    g.FillPath(br, tp);
                }

                using (var font = new Font("Segoe UI", topRect.Height * 0.72f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                using (var fg = new SolidBrush(Color.FromArgb(80, 28, 135)))
                {
                    g.DrawString("K", font, fg, new RectangleF(topRect.Left, topRect.Top + topRect.Height * 0.03f, topRect.Width, topRect.Height), sf);
                }
            }
            return bmp;
        }

        private static Bitmap RenderCalligraphyTileIcon(int px, string glyph, Color topColor, Color bottomColor)
        {
            var bmp = new Bitmap(px, px, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);

                float s = px;
                var tile = new RectangleF(s * 0.08f, s * 0.12f, s * 0.72f, s * 0.78f);
                using (GraphicsPath tp = CreateRoundedPath(tile, s * 0.14f))
                using (var br = new LinearGradientBrush(new PointF(tile.Left, tile.Top), new PointF(tile.Left, tile.Bottom), topColor, bottomColor))
                {
                    g.FillPath(br, tp);
                    using (var pen = new Pen(Color.FromArgb(90, 0, 0, 0), Math.Max(1f, s * 0.03f)))
                        g.DrawPath(pen, tp);
                }

                using (var font = new Font("Microsoft JhengHei UI", tile.Height * 0.62f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                using (var fg = new SolidBrush(Color.White))
                {
                    g.DrawString(glyph, font, fg, new RectangleF(tile.Left, tile.Top + s * 0.02f, tile.Width, tile.Height), sf);
                }

                // Warm cedar brush accent (homage to classic KeyKey calligraphy tile icons)
                using (var penShaft = new Pen(Color.FromArgb(217, 152, 74), Math.Max(2.2f, s * 0.10f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                using (var penTip = new Pen(Color.FromArgb(45, 35, 30), Math.Max(1.8f, s * 0.085f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.DrawLine(penShaft, s * 0.92f, s * 0.22f, s * 0.72f, s * 0.72f);
                    g.DrawLine(penTip, s * 0.72f, s * 0.72f, s * 0.66f, s * 0.87f);
                }
            }
            return bmp;
        }

        private static Bitmap RenderToolbarIcon(int kind, int px)
        {
            if (kind == 1) return RenderCalligraphyTileIcon(px, "粵", Color.FromArgb(147, 51, 234), Color.FromArgb(91, 33, 182));
            if (kind == 2) return RenderCalligraphyTileIcon(px, "注", Color.FromArgb(245, 158, 11), Color.FromArgb(180, 83, 9));
            if (kind == 3) return RenderCalligraphyTileIcon(px, "倉", Color.FromArgb(22, 163, 74), Color.FromArgb(21, 128, 61));
            if (kind == 4) return RenderCalligraphyTileIcon(px, "泛", Color.FromArgb(100, 116, 139), Color.FromArgb(51, 65, 85));
            if (kind == 8) return RenderKeyKeyEmblemBitmap(px);

            var bmp = new Bitmap(px, px, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);
                float s = px;

                if (kind == 0)
                {
                    // General: tactile porcelain rocker switch plate (homage to KeyKey general.ico)
                    var plate = new RectangleF(s * 0.12f, s * 0.08f, s * 0.76f, s * 0.84f);
                    using (GraphicsPath pp = CreateRoundedPath(plate, s * 0.14f))
                    using (var br = new LinearGradientBrush(new PointF(plate.Left, plate.Top), new PointF(plate.Left, plate.Bottom), Color.White, Color.FromArgb(222, 228, 236)))
                    using (var pen = new Pen(Color.FromArgb(148, 163, 184), Math.Max(1f, s * 0.035f)))
                    {
                        g.FillPath(br, pp);
                        g.DrawPath(pen, pp);
                    }
                    var well = new RectangleF(s * 0.34f, s * 0.24f, s * 0.32f, s * 0.52f);
                    using (GraphicsPath wp = CreateRoundedPath(well, s * 0.07f))
                    using (var br = new SolidBrush(Color.FromArgb(203, 213, 225)))
                    using (var pen = new Pen(Color.FromArgb(100, 116, 139), Math.Max(1f, s * 0.03f)))
                    {
                        g.FillPath(br, wp);
                        g.DrawPath(pen, wp);
                    }
                    var rocker = new RectangleF(s * 0.38f, s * 0.28f, s * 0.24f, s * 0.22f);
                    using (GraphicsPath rp = CreateRoundedPath(rocker, s * 0.05f))
                    using (var br = new SolidBrush(Color.FromArgb(109, 40, 217)))
                    {
                        g.FillPath(br, rp);
                    }
                }
                else if (kind == 5)
                {
                    // Phrases: metallic database cylinder + warm vermilion book (homage to KeyKey phrase.ico)
                    var cyl = new RectangleF(s * 0.12f, s * 0.18f, s * 0.54f, s * 0.66f);
                    using (var br = new LinearGradientBrush(new PointF(cyl.Left, cyl.Top), new PointF(cyl.Right, cyl.Top), Color.FromArgb(100, 116, 139), Color.FromArgb(203, 213, 225)))
                    {
                        g.FillRectangle(br, cyl.Left, cyl.Top + s * 0.08f, cyl.Width, cyl.Height - s * 0.16f);
                        g.FillEllipse(br, cyl.Left, cyl.Bottom - s * 0.18f, cyl.Width, s * 0.18f);
                    }
                    using (var topBr = new SolidBrush(Color.FromArgb(226, 232, 240)))
                    using (var pen = new Pen(Color.FromArgb(71, 85, 105), Math.Max(1f, s * 0.03f)))
                    {
                        g.FillEllipse(topBr, cyl.Left, cyl.Top, cyl.Width, s * 0.18f);
                        g.DrawEllipse(pen, cyl.Left, cyl.Top, cyl.Width, s * 0.18f);
                    }
                    var book = new RectangleF(s * 0.44f, s * 0.34f, s * 0.46f, s * 0.54f);
                    using (GraphicsPath bp = CreateRoundedPath(book, s * 0.08f))
                    using (var br = new LinearGradientBrush(new PointF(book.Left, book.Top), new PointF(book.Left, book.Bottom), Color.FromArgb(234, 88, 12), Color.FromArgb(194, 65, 12)))
                    using (var pen = new Pen(Color.White, Math.Max(1f, s * 0.03f)))
                    {
                        g.FillPath(br, bp);
                        g.DrawPath(pen, bp);
                    }
                }
                else if (kind == 6)
                {
                    // Symbols & Snippets: teal-jade symbol tile
                    var tile = new RectangleF(s * 0.10f, s * 0.10f, s * 0.80f, s * 0.80f);
                    using (GraphicsPath tp = CreateRoundedPath(tile, s * 0.16f))
                    using (var br = new LinearGradientBrush(new PointF(tile.Left, tile.Top), new PointF(tile.Left, tile.Bottom), Color.FromArgb(20, 184, 166), Color.FromArgb(15, 118, 110)))
                    {
                        g.FillPath(br, tp);
                    }
                    using (var font = new Font("Microsoft JhengHei UI", s * 0.52f, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    using (var fg = new SolidBrush(Color.White))
                    {
                        g.DrawString("※", font, fg, tile, sf);
                    }
                }
                else
                {
                    // Appearance & Sound: brushed-steel gear (homage to KeyKey misc.ico)
                    float cx = s * 0.5f, cy = s * 0.5f, outerR = s * 0.40f, innerR = s * 0.28f;
                    using (var gearBrush = new LinearGradientBrush(new PointF(0, 0), new PointF(0, s), Color.FromArgb(148, 163, 184), Color.FromArgb(71, 85, 105)))
                    using (var toothPen = new Pen(Color.FromArgb(71, 85, 105), Math.Max(3f, s * 0.14f)))
                    {
                        for (int t = 0; t < 8; ++t)
                        {
                            double ang = t * Math.PI / 4.0;
                            float x1 = cx + (float)(Math.Cos(ang) * (innerR * 0.5f));
                            float y1 = cy + (float)(Math.Sin(ang) * (innerR * 0.5f));
                            float x2 = cx + (float)(Math.Cos(ang) * outerR);
                            float y2 = cy + (float)(Math.Sin(ang) * outerR);
                            g.DrawLine(toothPen, x1, y1, x2, y2);
                        }
                        g.FillEllipse(gearBrush, cx - innerR, cy - innerR, innerR * 2f, innerR * 2f);
                    }
                    float holeR = s * 0.12f;
                    using (var holeBrush = new SolidBrush(Color.FromArgb(244, 246, 250)))
                    using (var holePen = new Pen(Color.FromArgb(51, 65, 85), Math.Max(1f, s * 0.03f)))
                    {
                        g.FillEllipse(holeBrush, cx - holeR, cy - holeR, holeR * 2f, holeR * 2f);
                        g.DrawEllipse(holePen, cx - holeR, cy - holeR, holeR * 2f, holeR * 2f);
                    }
                }
            }
            return bmp;
        }

        private sealed class KeyKeyToolbarPanel : Panel
        {
            public KeyKeyToolbarPanel()
            {
                DoubleBuffered = true;
                ResizeRedraw = true;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                var rect = ClientRectangle;
                if (rect.Width <= 0 || rect.Height <= 0) return;
                using (var br = new LinearGradientBrush(
                    new Point(0, 0), new Point(0, rect.Height),
                    Color.FromArgb(250, 251, 253), Color.FromArgb(236, 240, 246)))
                {
                    e.Graphics.FillRectangle(br, rect);
                }
                using (var pen = new Pen(Color.FromArgb(208, 215, 226)))
                {
                    e.Graphics.DrawLine(pen, 0, rect.Height - 1, rect.Width, rect.Height - 1);
                }
            }
        }

        private sealed class ToolbarTabButton : Control
        {
            private Bitmap _icon;
            private readonly Func<float> _getDpiScale;
            private bool _selected;
            private bool _hovered;

            public bool Selected
            {
                get { return _selected; }
                set { if (_selected != value) { _selected = value; Invalidate(); } }
            }

            public ToolbarTabButton(string label, Bitmap icon, Func<float> getDpiScale = null)
            {
                Text = label;
                _icon = icon;
                _getDpiScale = getDpiScale;
                DoubleBuffered = true;
                ResizeRedraw = true;
                Cursor = Cursors.Hand;
                TabStop = true;
                SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
                BackColor = Color.Transparent;
            }

            public void SetIcon(Bitmap icon)
            {
                _icon = icon;
                Invalidate();
            }

            protected override bool IsInputKey(Keys keyData)
            {
                Keys keyCode = keyData & Keys.KeyCode;
                if (keyCode == Keys.Left || keyCode == Keys.Right)
                {
                    return true;
                }
                return base.IsInputKey(keyData);
            }

            internal bool AcceptsInputKeyForTest(Keys keyData)
            {
                return IsInputKey(keyData);
            }

            protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

                Rectangle r = ClientRectangle;
                float dpi = _getDpiScale != null ? Math.Max(1f, Math.Min(3f, _getDpiScale())) : WinFormsDpiHelper.GetDpiScale(this);
                var pill = new RectangleF(3f * dpi, 4f * dpi, Math.Max(1f, r.Width - 6f * dpi), Math.Max(1f, r.Height - 8f * dpi));
                if (_selected)
                {
                    using (GraphicsPath p = CreateRoundedPath(pill, 7f * dpi))
                    using (var br = new LinearGradientBrush(new PointF(pill.Left, pill.Top), new PointF(pill.Left, pill.Bottom),
                        Color.FromArgb(228, 238, 253), Color.FromArgb(207, 225, 250)))
                    using (var pen = new Pen(Color.FromArgb(147, 184, 238)))
                    {
                        g.FillPath(br, p);
                        g.DrawPath(pen, p);
                    }
                }
                else if (_hovered)
                {
                    using (GraphicsPath p = CreateRoundedPath(pill, 7f * dpi))
                    using (var br = new SolidBrush(Color.FromArgb(110, 224, 232, 244)))
                    {
                        g.FillPath(br, p);
                    }
                }

                Color fgColor = _selected ? Color.FromArgb(30, 58, 138) : Color.FromArgb(45, 55, 72);
                using (var font = WinFormsDpiHelper.CreateFont("Microsoft JhengHei UI", 8.5f, dpi, _selected ? FontStyle.Bold : FontStyle.Regular))
                {
                    Size measured = TextRenderer.MeasureText(Text ?? string.Empty, font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                    float labelH = Math.Max(15f * dpi, measured.Height + 2f * dpi);
                    float gap = 2f * dpi;
                    int nativeSz = _icon != null ? _icon.Width : (int)Math.Round(32f * dpi);
                    int maxAvail = Math.Max(16, Math.Min(r.Width - (int)Math.Round(12f * dpi), r.Height - (int)Math.Ceiling(labelH + gap + 12f * dpi)));
                    int iconSz = Math.Min(nativeSz, maxAvail);
                    float totalH = iconSz + gap + labelH;
                    int iy = Math.Max((int)Math.Ceiling(pill.Top + 3f * dpi), (int)Math.Round((r.Height - totalH) * 0.5f));
                    int ix = (r.Width - iconSz) / 2;
                    if (_icon != null)
                    {
                        if (iconSz == _icon.Width && iconSz == _icon.Height)
                        {
                            g.InterpolationMode = InterpolationMode.NearestNeighbor;
                            g.DrawImageUnscaled(_icon, ix, iy);
                        }
                        else
                        {
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.DrawImage(_icon, new Rectangle(ix, iy, iconSz, iconSz));
                        }
                    }

                    var textRect = new Rectangle(
                        (int)Math.Round(3f * dpi),
                        (int)Math.Round(iy + iconSz + gap),
                        Math.Max(1, r.Width - (int)Math.Round(6f * dpi)),
                        (int)Math.Ceiling(labelH));
                    TextRenderer.DrawText(
                        g,
                        Text ?? string.Empty,
                        font,
                        textRect,
                        fgColor,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                }
            }
        }

        private sealed class CandidatePreviewPanel : Panel
        {
            public Func<string> GetThemeMode;
            public Func<bool> GetHorizontal;
            public Func<int> GetFontSize;
            public Func<float> GetDpiScale;
            public Func<string> GetHighlightColor;
            public Func<string> GetBackgroundColor;
            public Func<string> GetTextColor;

            public CandidatePreviewPanel()
            {
                DoubleBuffered = true;
                ResizeRedraw = true;
            }

            private static bool TryParseNamedColor(string name, out Color color)
            {
                color = Color.Empty;
                if (string.IsNullOrWhiteSpace(name)) return false;
                string n = name.Trim();
                if (n.StartsWith("#", StringComparison.Ordinal) && n.Length == 7)
                {
                    int rgb;
                    if (int.TryParse(n.Substring(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out rgb))
                    {
                        color = Color.FromArgb(255, (rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
                        return true;
                    }
                }
                if (string.Equals(n, "Purple", StringComparison.OrdinalIgnoreCase)) { color = Color.FromArgb(128, 0, 128); return true; }
                if (string.Equals(n, "Blue", StringComparison.OrdinalIgnoreCase)) { color = Color.FromArgb(37, 99, 235); return true; }
                if (string.Equals(n, "Green", StringComparison.OrdinalIgnoreCase)) { color = Color.FromArgb(22, 163, 74); return true; }
                if (string.Equals(n, "Red", StringComparison.OrdinalIgnoreCase)) { color = Color.FromArgb(220, 38, 38); return true; }
                if (string.Equals(n, "Orange", StringComparison.OrdinalIgnoreCase)) { color = Color.FromArgb(234, 88, 12); return true; }
                if (string.Equals(n, "Yellow", StringComparison.OrdinalIgnoreCase)) { color = Color.FromArgb(202, 138, 4); return true; }
                if (string.Equals(n, "Black", StringComparison.OrdinalIgnoreCase)) { color = Color.FromArgb(24, 24, 28); return true; }
                if (string.Equals(n, "DarkGray", StringComparison.OrdinalIgnoreCase)) { color = Color.FromArgb(51, 51, 58); return true; }
                if (string.Equals(n, "LightGray", StringComparison.OrdinalIgnoreCase)) { color = Color.FromArgb(226, 232, 240); return true; }
                if (string.Equals(n, "White", StringComparison.OrdinalIgnoreCase)) { color = Color.FromArgb(252, 252, 254); return true; }
                return false;
            }

            private static bool IsWindowsAppDarkMode()
            {
                try
                {
                    using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false))
                    {
                        if (key != null)
                        {
                            object val = key.GetValue("AppsUseLightTheme");
                            if (val is int)
                            {
                                return ((int)val) == 0;
                            }
                        }
                    }
                }
                catch
                {
                }
                return false;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

                string theme = GetThemeMode != null ? GetThemeMode() : "Auto";
                bool horiz = GetHorizontal != null && GetHorizontal();
                int fontPt = GetFontSize != null ? Math.Max(11, Math.Min(24, GetFontSize())) : 14;

                bool classic = string.Equals(theme, "Classic", StringComparison.OrdinalIgnoreCase);
                bool autoDark = string.Equals(theme, "Auto", StringComparison.OrdinalIgnoreCase) && IsWindowsAppDarkMode();
                bool dark = classic || string.Equals(theme, "Dark", StringComparison.OrdinalIgnoreCase) || autoDark;

                Color cardBg = classic ? Color.FromArgb(28, 25, 36) : (dark ? Color.FromArgb(38, 38, 41) : Color.FromArgb(250, 250, 252));
                Color border = classic ? Color.FromArgb(125, 64, 173) : (dark ? Color.FromArgb(72, 72, 78) : Color.FromArgb(209, 213, 219));
                Color hlBg = classic ? Color.FromArgb(115, 54, 166) : (dark ? Color.FromArgb(61, 69, 84) : Color.FromArgb(230, 240, 252));
                Color txt = dark ? Color.FromArgb(245, 245, 248) : Color.FromArgb(25, 25, 30);
                Color sub = classic ? Color.FromArgb(194, 184, 214) : (dark ? Color.FromArgb(173, 173, 184) : Color.FromArgb(107, 114, 128));
                Color badgeBg = dark ? Color.FromArgb(58, 58, 66) : Color.FromArgb(228, 232, 238);

                Color custom;
                if (GetBackgroundColor != null && TryParseNamedColor(GetBackgroundColor(), out custom))
                {
                    cardBg = custom;
                    double luma = (0.299 * custom.R + 0.587 * custom.G + 0.114 * custom.B) / 255.0;
                    bool customDark = (luma < 0.5);
                    if (customDark != dark)
                    {
                        dark = customDark;
                        border = dark ? Color.FromArgb(72, 72, 78) : Color.FromArgb(209, 213, 219);
                        hlBg = dark ? Color.FromArgb(61, 69, 84) : Color.FromArgb(230, 240, 252);
                        txt = dark ? Color.FromArgb(245, 245, 248) : Color.FromArgb(25, 25, 30);
                        sub = dark ? Color.FromArgb(173, 173, 184) : Color.FromArgb(107, 114, 128);
                        badgeBg = dark ? Color.FromArgb(58, 58, 66) : Color.FromArgb(228, 232, 238);
                    }
                }
                if (GetHighlightColor != null && TryParseNamedColor(GetHighlightColor(), out custom))
                {
                    hlBg = custom;
                }
                if (GetTextColor != null && TryParseNamedColor(GetTextColor(), out custom))
                {
                    txt = custom;
                }

                g.Clear(Color.FromArgb(241, 245, 249));
                string[] items = new[] { "唔該晒", "唔該", "唔好意思" };
                float dpi = GetDpiScale != null ? Math.Max(1f, Math.Min(3f, GetDpiScale())) : WinFormsDpiHelper.GetDpiScale(this);
                float padX = 12f * dpi;
                float padY = 6f * dpi;
                float availW = Math.Max(120f * dpi, Width - padX * 2f);
                float availH = Math.Max(64f * dpi, Height - padY * 2f);

                float drawPt = Math.Min(18f, fontPt);
                float rowH = 26f * dpi;
                float footerH = 18f * dpi;
                float keyW = 18f * dpi;
                float pageW = 36f * dpi;
                float boxW = 196f * dpi;
                float boxH = 100f * dpi;
                float[] itemPillW = new float[items.Length];

                using (var footerFont = WinFormsDpiHelper.CreateFont("Segoe UI", 8.5f, dpi, FontStyle.Regular))
                using (var sfMeasure = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap })
                {
                    footerH = Math.Max(16f * dpi, (float)Math.Ceiling(footerFont.GetHeight(g) + 4f * dpi));
                    pageW = (float)Math.Ceiling(g.MeasureString("(1/2)", footerFont, PointF.Empty, sfMeasure).Width + 10f * dpi);
                    float vertFooterW = (float)Math.Ceiling(g.MeasureString("(1/2)  ▲ ▼", footerFont, PointF.Empty, sfMeasure).Width + 18f * dpi);

                    while (drawPt >= 9f)
                    {
                        using (var testCand = WinFormsDpiHelper.CreateFont("Microsoft JhengHei UI", drawPt, dpi, FontStyle.Regular))
                        using (var testKey = WinFormsDpiHelper.CreateFont("Segoe UI", Math.Max(8.5f, drawPt * 0.78f), dpi, FontStyle.Bold))
                        {
                            rowH = Math.Max(24f * dpi, (float)Math.Ceiling(testCand.GetHeight(g) + 6f * dpi));
                            keyW = Math.Max(18f * dpi, (float)Math.Ceiling(g.MeasureString("0", testKey, PointF.Empty, sfMeasure).Width + 8f * dpi));
                            float sumRowW = 10f * dpi;
                            float maxVertRowW = 0f;
                            for (int i = 0; i < items.Length; ++i)
                            {
                                float tw = (float)Math.Ceiling(g.MeasureString(items[i], testCand, PointF.Empty, sfMeasure).Width + 4f * dpi);
                                itemPillW[i] = 10f * dpi + keyW + 5f * dpi + tw + 8f * dpi;
                                sumRowW += itemPillW[i] + (i + 1 < items.Length ? 6f * dpi : 0f);
                                float vw = 12f * dpi + keyW + 8f * dpi + tw + 12f * dpi;
                                if (vw > maxVertRowW) maxVertRowW = vw;
                            }

                            if (horiz)
                            {
                                boxW = sumRowW + 8f * dpi + pageW + 8f * dpi;
                                boxH = rowH + 16f * dpi;
                            }
                            else
                            {
                                boxW = Math.Max(184f * dpi, Math.Max(maxVertRowW + 16f * dpi, vertFooterW + 20f * dpi));
                                boxH = 8f * dpi + items.Length * rowH + 4f * dpi + footerH + 6f * dpi;
                            }

                            if (boxW <= availW && boxH <= availH)
                            {
                                break;
                            }
                        }
                        drawPt -= 1f;
                    }

                    boxW = Math.Min(availW, boxW);
                    boxH = Math.Min(availH, boxH);

                    using (var candFont = WinFormsDpiHelper.CreateFont("Microsoft JhengHei UI", Math.Max(9f, drawPt), dpi, FontStyle.Regular))
                    using (var keyFont = WinFormsDpiHelper.CreateFont("Segoe UI", Math.Max(8.5f, Math.Max(9f, drawPt) * 0.78f), dpi, FontStyle.Bold))
                    using (var hlBr = new SolidBrush(hlBg))
                    using (var badgeBr = new SolidBrush(badgeBg))
                    using (var txtBr = new SolidBrush(txt))
                    using (var subBr = new SolidBrush(sub))
                    using (var sf = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                    using (var sfCenter = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
                    using (var sfRight = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
                    {
                        float bx = padX;
                        float by = Math.Max(padY, (Height - boxH) * 0.5f);
                        var box = new RectangleF(bx, by, boxW, boxH);

                        using (GraphicsPath bp = CreateRoundedPath(box, 8f * dpi))
                        using (var bgBr = new SolidBrush(cardBg))
                        using (var bdPen = new Pen(border, Math.Max(1f, 1.2f * dpi)))
                        {
                            g.FillPath(bgBr, bp);
                            g.DrawPath(bdPen, bp);
                        }

                        if (horiz)
                        {
                            float curX = bx + 10f * dpi;
                            float cy = by + (boxH - rowH) * 0.5f;
                            float maxItemsRight = bx + boxW - pageW - 10f * dpi;
                            for (int i = 0; i < items.Length; ++i)
                            {
                                float pillW = itemPillW[i];
                                if (curX + pillW > maxItemsRight && i > 0)
                                {
                                    break;
                                }
                                float drawW = Math.Min(pillW, Math.Max(24f * dpi, maxItemsRight - curX));
                                var ir = new RectangleF(curX, cy, drawW, rowH);
                                bool sel = (i == 0);
                                if (sel)
                                {
                                    using (GraphicsPath hp = CreateRoundedPath(ir, 5f * dpi))
                                        g.FillPath(hlBr, hp);
                                }
                                var badgeR = new RectangleF(ir.Left + 5f * dpi, ir.Top + 3f * dpi, keyW, Math.Max(12f * dpi, ir.Height - 6f * dpi));
                                using (GraphicsPath kb = CreateRoundedPath(badgeR, 3.5f * dpi))
                                    g.FillPath(badgeBr, kb);
                                g.DrawString((i + 1).ToString(), keyFont, sel ? txtBr : subBr, badgeR, sfCenter);
                                float textX = badgeR.Right + 5f * dpi;
                                g.DrawString(items[i], candFont, txtBr, new RectangleF(textX, ir.Top, Math.Max(8f, ir.Right - textX - 4f * dpi), ir.Height), sf);
                                curX += drawW + 6f * dpi;
                            }
                            g.DrawString("(1/2)", footerFont, subBr, new RectangleF(bx + boxW - pageW - 8f * dpi, cy, pageW, rowH), sfRight);
                        }
                        else
                        {
                            float topY = by + 6f * dpi;
                            float effRowH = Math.Min(rowH, Math.Max(18f * dpi, (boxH - footerH - 14f * dpi) / items.Length));
                            for (int i = 0; i < items.Length; ++i)
                            {
                                var ir = new RectangleF(bx + 8f * dpi, topY + i * effRowH, boxW - 16f * dpi, Math.Max(16f * dpi, effRowH - 2f * dpi));
                                bool sel = (i == 0);
                                if (sel)
                                {
                                    using (GraphicsPath hp = CreateRoundedPath(ir, 5f * dpi))
                                        g.FillPath(hlBr, hp);
                                }
                                var badgeR = new RectangleF(ir.Left + 5f * dpi, ir.Top + 2f * dpi, keyW, Math.Max(12f * dpi, ir.Height - 4f * dpi));
                                using (GraphicsPath kb = CreateRoundedPath(badgeR, 3.5f * dpi))
                                    g.FillPath(badgeBr, kb);
                                g.DrawString((i + 1).ToString(), keyFont, sel ? txtBr : subBr, badgeR, sfCenter);
                                float textX = badgeR.Right + 7f * dpi;
                                g.DrawString(items[i], candFont, txtBr, new RectangleF(textX, ir.Top, Math.Max(8f, ir.Right - textX - 6f * dpi), ir.Height), sf);
                            }
                            float footerY = Math.Max(topY + items.Length * effRowH + 2f * dpi, by + boxH - footerH - 4f * dpi);
                            g.DrawString("(1/2)  ▲ ▼", footerFont, subBr, new RectangleF(bx + 12f * dpi, footerY, boxW - 24f * dpi, footerH), sf);
                        }
                    }
                }
            }
        }

        private void SelectPage(Panel page)
        {
            if (page == null || page == _activePage) return;
            if (_activePage == _tabGeneric)
            {
                CommitActiveGenericControlsToDoc();
            }
            _activePage = page;
            for (int i = 0; i < _pages.Count; ++i)
            {
                bool isTarget = (_pages[i] == page);
                if (isTarget)
                {
                    bool wasHidden = !_pages[i].Visible;
                    _pages[i].Visible = true;
                    if (_activeLayoutBatch == null && wasHidden)
                    {
                        _pages[i].PerformLayout();
                    }
                }
                else if (_pages[i].Visible)
                {
                    _pages[i].Visible = false;
                }
                if (i < _toolbarButtons.Count)
                {
                    _toolbarButtons[i].Selected = isTarget;
                }
            }
            if (page == _tabGeneric)
            {
                LoadSelectedGenericPane();
            }
            else if (page == _tabCangjieSimplex)
            {
                LoadCangjieSimplexControlsFromDocs();
            }
            else if (page == _tabPhrases)
            {
                EnsurePhraseGridLoaded();
                if (_activeLayoutBatch == null && _phraseGrid != null && !_phraseGrid.IsDisposed)
                {
                    _phraseGrid.PerformLayout();
                }
            }
            else if (page == _tabSnippets)
            {
                EnsureSnippetsPopulated();
            }
            else if (page == _tabAppearance && _previewPanel != null)
            {
                _previewPanel.Invalidate();
            }
            else if (page == _tabAbout)
            {
                EnsureAboutEmblemLoaded();
            }
        }

        private void MarkDirty()
        {
            if (_suppressDirty || _loadingGenericPane || _loadingCjSimplex || _loadingSnippetPane || _populatingModules)
            {
                return;
            }
            _isDirty = true;
            if (_btnApply != null)
            {
                _btnApply.Enabled = true;
            }
        }

        private void ClearDirty()
        {
            _isDirty = false;
            if (_btnApply != null)
            {
                _btnApply.Enabled = false;
            }
        }

        private void WireDirtyHandlers()
        {
            WireDirtyRecursive(this);
        }

        private void WireDirtyRecursive(Control root)
        {
            foreach (Control c in root.Controls)
            {
                if (c == _txtNewPhrase || c == _txtNewReading || c == _txtPhraseFilter || c == _cmbPhraseReadingMode ||
                    c == _txtLiveSandbox || c == _txtNewSnippetCategory || c == _txtNewSnippetItem ||
                    c == _lstGenericModules || c == _lstSnippetCategories || c == _lstSnippetItems ||
                    c == _cmbCjGeneration || c == _chkModules)
                {
                    continue;
                }
                if (c is CheckBox) ((CheckBox)c).CheckedChanged += (s, e) => MarkDirty();
                else if (c is ComboBox) ((ComboBox)c).SelectedIndexChanged += (s, e) => MarkDirty();
                else if (c is NumericUpDown) ((NumericUpDown)c).ValueChanged += (s, e) => MarkDirty();
                else if (c is TextBox) ((TextBox)c).TextChanged += (s, e) => MarkDirty();
                else if (c is CheckedListBox) ((CheckedListBox)c).ItemCheck += (s, e) => MarkDirty();

                if (c.HasChildren)
                {
                    WireDirtyRecursive(c);
                }
            }
        }

        private void InitializeUi(bool isRebuild = false)
        {
            _dpiScale = GetDpiScale();
            string appVer = UpdateChecker.GetCurrentVersion();
            Text = T(
                "KeyKey \u504F\u597D\u8A2D\u5B9A (v" + appVer + ")",
                "KeyKey \u504F\u597D\u8BBE\u7F6E (v" + appVer + ")",
                "KeyKey Preferences (v" + appVer + ")");
            Font = F(9.5f);
            MinimumSize = WinFormsDpiHelper.ClampToWorkingArea(SSize(840, 620), _dpiScale, _testDpiScale.HasValue);
            if (!isRebuild)
            {
                _appIcon = TryExtractAppIcon();
                if (_appIcon != null)
                {
                    Icon = _appIcon;
                }
                AutoScaleMode = AutoScaleMode.None;
                Size = WinFormsDpiHelper.ClampToWorkingArea(SSize(880, 690), _dpiScale, _testDpiScale.HasValue);
                StartPosition = FormStartPosition.CenterScreen;
                BackColor = Color.FromArgb(248, 250, 252);
                AllowDrop = true;
                DragEnter += OnFormDragEnter;
                DragDrop += OnFormDragDrop;
            }
            else if (Width < MinimumSize.Width || Height < MinimumSize.Height)
            {
                Size = new Size(Math.Max(Width, MinimumSize.Width), Math.Max(Height, MinimumSize.Height));
            }

            var root = SuspendBox(new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 3,
                Margin = new Padding(0),
                Padding = new Padding(0)
            });
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            // Authentic KeyKey top icon-toolbar strip (Per-Monitor DPI scaled)
            int iconPx = Math.Max(32, Math.Min(64, S(32)));
            int stripH = S(76);
            _toolbarStrip = SuspendBox(new KeyKeyToolbarPanel
            {
                Dock = DockStyle.Top,
                Height = stripH,
                Padding = SPad(6, 0, 6, 0)
            });

            var toolbarGrid = SuspendBox(new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 9,
                RowCount = 1,
                BackColor = Color.Transparent,
                Margin = new Padding(0),
                Padding = new Padding(0)
            });

            _tabGeneral = BuildGeneralTab();
            _tabCantonese = BuildCantoneseTab();
            _tabPhonetic = BuildPhoneticTab();
            _tabCangjieSimplex = BuildCangjieSimplexTab();
            _tabGeneric = BuildGenericTab();
            _tabPhrases = BuildPhrasesTab();
            _tabSnippets = BuildSnippetsTab();
            _tabAppearance = BuildAppearanceTab();
            _tabAbout = BuildAboutTab();

            var navSpecs = new[]
            {
                Tuple.Create(0, T("一般", "常规", "General"), _tabGeneral),
                Tuple.Create(1, T("粵語", "粤语", "Cantonese"), _tabCantonese),
                Tuple.Create(3, T("倉頡／速成", "仓颉／速成", "Cangjie"), _tabCangjieSimplex),
                Tuple.Create(4, T("通用", "通用", "Generic"), _tabGeneric),
                Tuple.Create(2, T("注音", "注音", "Phonetic"), _tabPhonetic),
                Tuple.Create(5, T("詞庫", "词库", "Phrases"), _tabPhrases),
                Tuple.Create(6, T("符號", "符号", "Snippets"), _tabSnippets),
                Tuple.Create(7, T("外觀", "外观", "Appearance"), _tabAppearance),
                Tuple.Create(8, T("關於", "关于", "About"), _tabAbout)
            };
            using (Font tabMeasureFont = WinFormsDpiHelper.CreateFont("Microsoft JhengHei UI", 8.5f, _dpiScale, FontStyle.Bold))
            {
                for (int i = 0; i < navSpecs.Length; ++i)
                {
                    Size tabSz = TextRenderer.MeasureText(navSpecs[i].Item2, tabMeasureFont, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                    float weight = Math.Max(S(52), tabSz.Width + S(12));
                    toolbarGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, weight));
                }
            }
            toolbarGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            _pageHost = SuspendBox(new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = Color.FromArgb(248, 250, 252),
                Padding = SPad(10, 8, 10, 4)
            });

            for (int i = 0; i < navSpecs.Length; ++i)
            {
                int idx = i;
                Panel pg = navSpecs[i].Item3;
                pg.Dock = DockStyle.Fill;
                pg.Visible = false;
                pg.BackColor = Color.FromArgb(248, 250, 252);
                _pages.Add(pg);
                _pageHost.Controls.Add(pg);

                _toolbarIconIds.Add(navSpecs[i].Item1);
                Bitmap ico = RenderToolbarIcon(navSpecs[i].Item1, iconPx);
                _toolbarIcons.Add(ico);
                var btn = new ToolbarTabButton(navSpecs[i].Item2, ico, () => _dpiScale) { Dock = DockStyle.Fill, Margin = new Padding(0) };
                btn.Click += (s, e) => SelectPage(_pages[idx]);
                btn.KeyDown += (s, e) =>
                {
                    if (e.KeyCode == Keys.Right) { SelectPage(_pages[(idx + 1) % _pages.Count]); _toolbarButtons[(idx + 1) % _pages.Count].Focus(); e.Handled = true; }
                    else if (e.KeyCode == Keys.Left) { int prev = (idx + _pages.Count - 1) % _pages.Count; SelectPage(_pages[prev]); _toolbarButtons[prev].Focus(); e.Handled = true; }
                };
                _toolbarButtons.Add(btn);
                toolbarGrid.Controls.Add(btn, i, 0);
            }

            _toolbarStrip.Controls.Add(toolbarGrid);
            root.Controls.Add(_toolbarStrip, 0, 0);
            root.Controls.Add(_pageHost, 0, 1);

            var footerBorder = SuspendBox(new Panel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                BackColor = Color.FromArgb(242, 245, 249),
                Padding = SPad(14, 8, 14, 10)
            });
            footerBorder.Paint += (s, e) =>
            {
                using (var pen = new Pen(Color.FromArgb(216, 222, 232)))
                    e.Graphics.DrawLine(pen, 0, 0, footerBorder.Width, 0);
            };

            var btnRow = SuspendBox(new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.RightToLeft,
                AutoSize = true,
                WrapContents = false
            });

            _btnApply = new Button { Text = T("套用(&A)", "应用(&A)", "&Apply"), AutoSize = true, MinimumSize = SSize(92, 32), Padding = SPad(10, 2, 10, 2), Margin = SPad(6, 0, 0, 0), Enabled = false };
            _btnCancel = new Button { Text = T("取消(&C)", "取消(&C)", "&Cancel"), AutoSize = true, MinimumSize = SSize(92, 32), Padding = SPad(10, 2, 10, 2), Margin = SPad(6, 0, 0, 0), DialogResult = DialogResult.Cancel };
            _btnOk = new Button { Text = T("確定(&O)", "确定(&O)", "&OK"), AutoSize = true, MinimumSize = SSize(92, 32), Padding = SPad(10, 2, 10, 2), Margin = new Padding(0), DialogResult = DialogResult.OK };

            _btnApply.Click += (s, e) => SaveSettings(true);
            _btnOk.Click += (s, e) => { SaveSettings(false); Close(); };
            _btnCancel.Click += (s, e) => Close();

            btnRow.Controls.Add(_btnApply);
            btnRow.Controls.Add(_btnCancel);
            btnRow.Controls.Add(_btnOk);
            footerBorder.Controls.Add(btnRow);
            root.Controls.Add(footerBorder, 0, 2);

            AcceptButton = _btnOk;
            CancelButton = _btnCancel;
            Controls.Add(root);
        }

        private void FitModuleListExactRows()
        {
            if (_chkModules == null || _chkModules.IsDisposed) return;
            int itemH = Math.Max(S(18), _chkModules.ItemHeight);
            int borderH = SystemInformation.Border3DSize.Height * 2;
            _chkModules.Height = itemH * 5 + borderH;
        }

        private void FitAllComboBoxes(Graphics measureGraphics = null)
        {
            Graphics ownedGraphics = measureGraphics == null ? Graphics.FromHwnd(IntPtr.Zero) : null;
            try
            {
                Graphics g = measureGraphics ?? ownedGraphics;
                WinFormsDpiHelper.FitComboBoxWidth(_cmbPrimaryIm, _dpiScale, 260, 440, Font, g);
                WinFormsDpiHelper.FitComboBoxWidth(_cmbInitialMode, _dpiScale, 200, 360, Font, g);
                WinFormsDpiHelper.FitComboBoxWidth(_cmbOneKeyTrigger, _dpiScale, 240, 440, Font, g);
                WinFormsDpiHelper.FitComboBoxWidth(_cmbSimpToggleKey, _dpiScale, 200, 360, Font, g);
                WinFormsDpiHelper.FitComboBoxWidth(_cmbRepeatCommitKey, _dpiScale, 200, 360, Font, g);
                WinFormsDpiHelper.FitComboBoxWidth(_cmbReverseLookup, _dpiScale, 260, 440, Font, g);
                WinFormsDpiHelper.FitComboBoxWidth(_cmbUiLang, _dpiScale, 200, 360, Font, g);
                WinFormsDpiHelper.FitComboBoxWidth(_cmbCantoScheme, _dpiScale, 260, 420, Font, g);
                WinFormsDpiHelper.FitComboBoxWidth(_cmbCantoSelKeys, _dpiScale, 200, 340, Font, g);
                WinFormsDpiHelper.FitComboBoxWidth(_cmbCantoSpaceMode, _dpiScale, 240, 440, Font, g);
                WinFormsDpiHelper.FitComboBoxWidth(_cmbBpmfLayout, _dpiScale, 220, 380, Font, g);
                WinFormsDpiHelper.FitComboBoxWidth(_cmbTradBpmfLayout, _dpiScale, 220, 380, Font, g);
                WinFormsDpiHelper.FitComboBoxWidth(_cmbSelKeys, _dpiScale, 200, 340, Font, g);
                WinFormsDpiHelper.FitComboBoxWidth(_cmbCjGeneration, _dpiScale, 260, 460, Font, g);
                WinFormsDpiHelper.FitComboBoxWidth(_cmbCjPunctStyle, _dpiScale, 260, 440, Font, g);
                WinFormsDpiHelper.FitComboBoxWidth(_cmbCandOrientation, _dpiScale, 240, 420, Font, g);
                WinFormsDpiHelper.FitComboBoxWidth(_cmbTheme, _dpiScale, 240, 420, Font, g);
                WinFormsDpiHelper.FitComboBoxWidth(_cmbHighlightColor, _dpiScale, 130, 220, Font, g);
                WinFormsDpiHelper.FitComboBoxWidth(_cmbCandBgColor, _dpiScale, 130, 220, Font, g);
                WinFormsDpiHelper.FitComboBoxWidth(_cmbCandTextColor, _dpiScale, 130, 220, Font, g);
                WinFormsDpiHelper.FitComboBoxWidth(_cmbPhraseReadingMode, _dpiScale, 96, 220, Font, g);
            }
            finally
            {
                if (ownedGraphics != null)
                {
                    ownedGraphics.Dispose();
                }
            }
        }

        private void OnFormDragEnter(object sender, DragEventArgs e)
        {
            if (e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (files != null)
                {
                    for (int i = 0; i < files.Length; ++i)
                    {
                        if (string.Equals(Path.GetExtension(files[i]), ".cin", StringComparison.OrdinalIgnoreCase))
                        {
                            e.Effect = DragDropEffects.Copy;
                            return;
                        }
                    }
                }
            }
            e.Effect = DragDropEffects.None;
        }

        private void OnFormDragDrop(object sender, DragEventArgs e)
        {
            if (e.Data == null || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files == null || files.Length == 0) return;

            bool wasDirtyBeforeCin = _isDirty;
            var importedIds = new List<string>();
            string lastImportedId = null;
            for (int i = 0; i < files.Length; ++i)
            {
                if (!string.Equals(Path.GetExtension(files[i]), ".cin", StringComparison.OrdinalIgnoreCase))
                    continue;
                CinTableInfo imported;
                if (CinHelper.InstallCinInteractive(this, _userDir, files[i], _lang, false, out imported) && imported != null)
                {
                    importedIds.Add(imported.ModuleId);
                    lastImportedId = imported.ModuleId;
                }
            }
            if (!string.IsNullOrEmpty(lastImportedId))
            {
                ApplyCinInventoryRefreshPreservingDirty(lastImportedId, importedIds, wasDirtyBeforeCin, true);
            }
        }

        private void AddRow(TableLayoutPanel grid, string labelText, Control control)
        {
            int row = grid.RowCount++;
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            if (!string.IsNullOrEmpty(labelText))
            {
                var lbl = new Label
                {
                    Text = labelText,
                    AutoSize = true,
                    UseMnemonic = false,
                    Anchor = AnchorStyles.Left | AnchorStyles.Top,
                    Margin = SPad(4, 5, 12, 5)
                };
                grid.Controls.Add(lbl, 0, row);
                control.Margin = SPad(4, 3, 4, 3);
                grid.Controls.Add(control, 1, row);
            }
            else
            {
                control.Margin = SPad(4, 3, 4, 3);
                grid.SetColumnSpan(control, 2);
                grid.Controls.Add(control, 0, row);
            }
        }

        private Panel BuildGeneralTab()
        {
            var page = SuspendBox(new Panel { AutoScroll = true, Padding = SPad(8, 2, 8, 6) });
            var stack = SuspendBox(new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                ColumnCount = 1,
                RowCount = 3
            });
            stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            stack.Controls.Add(new Label
            {
                Text = T("一般設定", "常规设置", "General Settings"),
                Font = F(11.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 41, 59),
                AutoSize = true,
                UseMnemonic = false,
                Margin = SPad(4, 1, 4, 4)
            }, 0, 0);

            var grpBasic = SuspendBox(new WinFormsDpiHelper.WidthAwareGroupBox
            {
                Text = T("基本設定", "基本设置", "Basic"),
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = SPad(10, 4, 10, 6),
                Margin = SPad(2, 0, 2, 6)
            });
            var basicGrid = SuspendBox(new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2 });
            basicGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            basicGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            _chkModules = new CheckedListBox
            {
                CheckOnClick = true,
                Width = S(380),
                Height = S(96),
                IntegralHeight = false
            };
            _chkModules.Font = F(9.5f);
            FitModuleListExactRows();
            _chkModules.ItemCheck += OnModuleItemCheck;
            AddRow(basicGrid, T("輸入法選單管理：", "输入法菜单管理：", "Module Management:"), _chkModules);

            _cmbPrimaryIm = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(280) };
            _cmbPrimaryIm.DisplayMember = "Value";
            AddRow(basicGrid, T("主要輸入法：", "主要输入法：", "Primary Input Method:"), _cmbPrimaryIm);

            _cmbInitialMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(220) };
            _cmbInitialMode.Items.AddRange(new object[]
            {
                new KeyValuePair<string, string>("Chinese", T("中文模式", "中文模式", "Chinese")),
                new KeyValuePair<string, string>("English", T("英文模式", "英文模式", "English"))
            });
            _cmbInitialMode.DisplayMember = "Value";
            AddRow(basicGrid, T("啟動時初始模式：", "启动时初始模式：", "Initial Input Mode:"), _cmbInitialMode);

            var toggleGrid = SuspendBox(new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                ColumnCount = 2,
                RowCount = 3,
                Margin = SPad(0, 2, 0, 0)
            });
            toggleGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            toggleGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            toggleGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            toggleGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            toggleGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            _chkShiftToggle = new CheckBox { Text = T("使用 Shift 鍵切換中／英文", "使用 Shift 键切换中／英文", "Shift toggles Chinese / English"), AutoSize = true, Margin = SPad(2, 2, 8, 2) };
            _chkCapsLockAlpha = new CheckBox { Text = T("使用 Caps Lock 切換中／英文", "使用 Caps Lock 切换中／英文", "Caps Lock toggles Chinese / English"), AutoSize = true, Margin = SPad(2, 2, 2, 2) };
            _chkShiftToggle.CheckedChanged += (s, e) =>
            {
                if (_suppressDirty) return;
                if (_chkShiftToggle.Checked && _chkCapsLockAlpha.Checked)
                {
                    _chkCapsLockAlpha.Checked = false;
                }
            };
            _chkCapsLockAlpha.CheckedChanged += (s, e) =>
            {
                if (_suppressDirty) return;
                if (_chkCapsLockAlpha.Checked && _chkShiftToggle.Checked)
                {
                    _chkShiftToggle.Checked = false;
                }
            };
            _chkCtrlBackslash = new CheckBox { Text = T("使用 Ctrl + \\ 切換輸入法", "使用 Ctrl + \\ 切换输入法", "Ctrl + \\ switches Input Method"), AutoSize = true, Margin = SPad(2, 2, 8, 2) };
            _chkShowNotify = new CheckBox { Text = T("切換模式時顯示提示視窗", "切换模式时显示提示窗口", "Show mode-switch notify window"), AutoSize = true, Margin = SPad(2, 2, 2, 2) };
            _chkAssociatedPhrase = new CheckBox { Text = T("啟用聯想詞", "启用联想词", "Enable Associated Phrases"), AutoSize = true, Margin = SPad(2, 2, 8, 2) };
            _chkSimplified = new CheckBox { Text = T("輸出簡體中文", "输出简体中文", "Output Simplified Chinese"), AutoSize = true, Margin = SPad(2, 2, 2, 2) };

            toggleGrid.Controls.Add(_chkShiftToggle, 0, 0);
            toggleGrid.Controls.Add(_chkCapsLockAlpha, 1, 0);
            toggleGrid.Controls.Add(_chkCtrlBackslash, 0, 1);
            toggleGrid.Controls.Add(_chkShowNotify, 1, 1);
            toggleGrid.Controls.Add(_chkAssociatedPhrase, 0, 2);
            toggleGrid.Controls.Add(_chkSimplified, 1, 2);
            AddRow(basicGrid, null, toggleGrid);

            grpBasic.Controls.Add(basicGrid);
            stack.Controls.Add(grpBasic, 0, 1);

            var grpKeys = SuspendBox(new WinFormsDpiHelper.WidthAwareGroupBox
            {
                Text = T("快速鍵與反查", "快捷键与反查", "Shortcut Keys && Lookup"),
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = SPad(10, 4, 10, 6),
                Margin = SPad(2, 0, 2, 4)
            });
            var keyGrid = SuspendBox(new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2 });
            keyGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            keyGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            _cmbOneKeyTrigger = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(240) };
            _cmbOneKeyTrigger.Items.AddRange(new object[]
            {
                new KeyValuePair<string, string>("", T("（停用）", "（禁用）", "(Disabled)")),
                new KeyValuePair<string, string>("msctrl", T("微軟注音標點（反引號及 Ctrl）", "微软注音标点（反引号及 Ctrl）", "Bopomofo punctuation + Ctrl")),
                new KeyValuePair<string, string>("ms", T("微軟注音標點（反引號）", "微软注音标点（反引号）", "Microsoft Bopomofo punctuation")),
                new KeyValuePair<string, string>("`", T("` (反引號，按兩次輸出 `)", "` (反引号，按两次输出 `)", "` (Backtick, press twice for `)")),
                new KeyValuePair<string, string>("~", T("~ (波浪號)", "~ (波浪号)", "~ (Tilde)"))
            });
            _cmbOneKeyTrigger.DisplayMember = "Value";
            AddRow(keyGrid, T("啟動一點通功能按鍵：", "启动一点通功能按键：", "Activate One-Key feature:"), _cmbOneKeyTrigger);

            _cmbSimpToggleKey = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(220) };
            _cmbSimpToggleKey.Items.Add(new KeyValuePair<string, string>("", T("（停用）", "（禁用）", "(Disabled)")));
            for (char c = 'a'; c <= 'z'; ++c)
            {
                string k = c.ToString();
                _cmbSimpToggleKey.Items.Add(new KeyValuePair<string, string>(k, "Ctrl + Alt + " + char.ToUpperInvariant(c)));
            }
            for (char d = '0'; d <= '9'; ++d)
            {
                string k = d.ToString();
                _cmbSimpToggleKey.Items.Add(new KeyValuePair<string, string>(k, "Ctrl + Alt + " + d));
            }
            _cmbSimpToggleKey.DisplayMember = "Value";
            _cmbSimpToggleKey.SelectedIndexChanged += (s, e) =>
            {
                if (_suppressDirty) return;
                string simpKey = SelectedComboKey(_cmbSimpToggleKey, "");
                string repKey = SelectedComboKey(_cmbRepeatCommitKey, "");
                if (!string.IsNullOrEmpty(simpKey) && !string.IsNullOrEmpty(repKey) &&
                    string.Equals(simpKey, repKey, StringComparison.OrdinalIgnoreCase))
                {
                    SelectComboByKey(_cmbRepeatCommitKey, "");
                }
            };
            AddRow(keyGrid, T("切換繁／簡體中文輸出：", "切换繁／简体中文输出：", "Switch Traditional/Simplified Chinese:"), _cmbSimpToggleKey);

            _cmbRepeatCommitKey = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(220) };
            _cmbRepeatCommitKey.Items.Add(new KeyValuePair<string, string>("", T("（停用）", "（禁用）", "(Disabled)")));
            for (char c = 'a'; c <= 'z'; ++c)
            {
                string k = c.ToString();
                _cmbRepeatCommitKey.Items.Add(new KeyValuePair<string, string>(k, "Ctrl + Alt + " + char.ToUpperInvariant(c)));
            }
            for (char d = '0'; d <= '9'; ++d)
            {
                string k = d.ToString();
                _cmbRepeatCommitKey.Items.Add(new KeyValuePair<string, string>(k, "Ctrl + Alt + " + d));
            }
            _cmbRepeatCommitKey.DisplayMember = "Value";
            _cmbRepeatCommitKey.SelectedIndexChanged += (s, e) =>
            {
                if (_suppressDirty) return;
                string repKey = SelectedComboKey(_cmbRepeatCommitKey, "");
                string simpKey = SelectedComboKey(_cmbSimpToggleKey, "");
                if (!string.IsNullOrEmpty(repKey) && !string.IsNullOrEmpty(simpKey) &&
                    string.Equals(simpKey, repKey, StringComparison.OrdinalIgnoreCase))
                {
                    SelectComboByKey(_cmbSimpToggleKey, repKey == "s" ? "t" : "s");
                }
            };
            AddRow(keyGrid, T("重複上一次輸入內容：", "重复上一次输入内容：", "Repeat last committed text:"), _cmbRepeatCommitKey);

            _cmbReverseLookup = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(280) };
            _cmbReverseLookup.DisplayMember = "Value";
            AddRow(keyGrid, T("字根 / 讀音反查：", "字根 / 读音反查：", "Reverse Lookup:"), _cmbReverseLookup);

            _cmbUiLang = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(220) };
            _cmbUiLang.Items.AddRange(new object[]
            {
                new KeyValuePair<string, string>("zh-HK", "繁體中文"),
                new KeyValuePair<string, string>("zh-CN", "简体中文"),
                new KeyValuePair<string, string>("en", "English")
            });
            _cmbUiLang.DisplayMember = "Value";
            AddRow(keyGrid, T("介面語言：", "界面语言：", "Interface Language:"), _cmbUiLang);

            grpKeys.Controls.Add(keyGrid);
            stack.Controls.Add(grpKeys, 0, 2);

            page.Controls.Add(stack);
            return page;
        }

        private Panel BuildCantoneseTab()
        {
            var page = SuspendBox(new Panel { AutoScroll = true, Padding = SPad(8, 4, 8, 8) });
            var stack = SuspendBox(new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                ColumnCount = 1,
                RowCount = 3
            });
            stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            stack.Controls.Add(new Label
            {
                Text = T("粵語設定", "粤语设置", "Cantonese Settings"),
                Font = F(11.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 41, 59),
                AutoSize = true,
                UseMnemonic = false,
                Margin = SPad(4, 2, 4, 8)
            }, 0, 0);

            var grpScheme = SuspendBox(new WinFormsDpiHelper.WidthAwareGroupBox
            {
                Text = T("拼音方案", "拼音方案", "Romanization"),
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = SPad(10, 6, 10, 10),
                Margin = SPad(2, 0, 2, 10)
            });
            var schemeGrid = SuspendBox(new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2 });
            schemeGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            schemeGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            _cmbCantoScheme = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(280) };
            _cmbCantoScheme.Items.AddRange(new object[]
            {
                new KeyValuePair<string, string>("Yale", T("耶魯粵語 (Yale)", "耶鲁粤语 (Yale)", "Yale Cantonese")),
                new KeyValuePair<string, string>("Jyutping", T("香港粵拼 (Jyutping)", "香港粤拼 (Jyutping)", "LSHK Jyutping")),
                new KeyValuePair<string, string>("SidneyLau", T("劉錫祥拼音 (Sidney Lau)", "刘锡祥拼音 (Sidney Lau)", "Sidney Lau")),
                new KeyValuePair<string, string>("EduHK", T("教育學院拼音 (EduHK)", "教育学院拼音 (EduHK)", "EduHK / ILE"))
            });
            _cmbCantoScheme.DisplayMember = "Value";
            _cmbCantoScheme.SelectedIndexChanged += (s, e) =>
            {
                if (_suppressDirty || _autoFillingReading) return;
                if (!_userEditedReading && _txtNewPhrase != null && !string.IsNullOrWhiteSpace(_txtNewPhrase.Text))
                {
                    AutoFillReadingsSilent();
                }
            };
            AddRow(schemeGrid, T("拼音方案：", "拼音方案：", "Scheme:"), _cmbCantoScheme);

            _chkCantoFuzzy = new CheckBox
            {
                Text = T("懶音容錯（n/l、ng、gw/g、-n/-ng、-t/-k）", "懒音容错（n/l、ng、gw/g、-n/-ng、-t/-k）", "Fuzzy Cantonese pronunciation (n/l, ng, gw/g)"),
                AutoSize = true
            };
            AddRow(schemeGrid, null, _chkCantoFuzzy);

            _chkCantoAbbrev = new CheckBox
            {
                Text = T("首字母簡拼（如 mgs → 唔該晒）", "首字母简拼（如 mgs → 唔该晒）", "Initial abbreviations (e.g. mgs → 唔該晒)"),
                AutoSize = true
            };
            AddRow(schemeGrid, null, _chkCantoAbbrev);

            grpScheme.Controls.Add(schemeGrid);
            stack.Controls.Add(grpScheme, 0, 1);

            var grpTyping = SuspendBox(new WinFormsDpiHelper.WidthAwareGroupBox
            {
                Text = T("輸入行為", "输入行为", "Typing"),
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = SPad(10, 6, 10, 10),
                Margin = SPad(2, 0, 2, 6)
            });
            var typingGrid = SuspendBox(new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2 });
            typingGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            typingGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            _cmbCantoSelKeys = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(220) };
            _cmbCantoSelKeys.Items.AddRange(new object[] { "1234567890", "123456789", "12345678", "asdfghjkl;", "asdfghjkl", "asdfzxcvb" });
            AddRow(typingGrid, T("選字按鍵：", "选字按键：", "Selection Keys:"), _cmbCantoSelKeys);

            _cmbCantoSpaceMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(280) };
            _cmbCantoSpaceMode.Items.AddRange(new object[]
            {
                new KeyValuePair<string, string>("NextPage", T("翻到下一頁候選字（經典粵語習慣）", "翻到下一页候选字（经典粤语习惯）", "Next candidate page")),
                new KeyValuePair<string, string>("SendCandidate", T("送出首選候選字詞", "送出首选候选字词", "Send first / highlighted candidate"))
            });
            _cmbCantoSpaceMode.DisplayMember = "Value";
            AddRow(typingGrid, T("空白鍵功能：", "空格键功能：", "Space Key:"), _cmbCantoSpaceMode);

            _numCantoBufferSize = new NumericUpDown { Minimum = 4, Maximum = 40, Value = 15, Width = S(92) };
            AddRow(typingGrid, T("緩衝區字數：", "缓冲区字数：", "Buffer Length:"), _numCantoBufferSize);

            _chkCantoDynamicFreq = new CheckBox
            {
                Text = T("依常用度自動排列同音候選字詞", "按常用频率自动排列同音候选字词", "Sort homophone candidates by usage frequency."),
                AutoSize = true
            };
            AddRow(typingGrid, null, _chkCantoDynamicFreq);

            _chkCantoNumericTones = new CheckBox
            {
                Text = T("以數字鍵 1–6 輸入聲調（預設 1–9, 0 直接選字，v/x/q 標調）", "使用数字键 1–6 输入声调（默认 1–9, 0 直接选字，v/x/q 标调）", "Use 1–6 for tones (default: 1–9, 0 selects, v/x/q tones)."),
                AutoSize = true
            };
            AddRow(typingGrid, null, _chkCantoNumericTones);

            _chkCantoEscClears = new CheckBox { Text = T("按 Esc 清除整個組字區", "按 Esc 清除整个组字区", "Clear entire composing buffer with Esc."), AutoSize = true };
            AddRow(typingGrid, null, _chkCantoEscClears);

            _chkCantoShiftUppercase = new CheckBox { Text = T("按 Shift + 字母輸出大寫英文", "按 Shift + 字母输出大写英文", "Shift + Letter outputs uppercase English."), AutoSize = true };
            AddRow(typingGrid, null, _chkCantoShiftUppercase);

            _chkCantoMoveCursor = new CheckBox { Text = T("選字後自動將游標移至下一個字", "选字后自动将光标移至下一个字", "Move cursor forward after selecting a candidate."), AutoSize = true };
            AddRow(typingGrid, null, _chkCantoMoveCursor);

            grpTyping.Controls.Add(typingGrid);
            stack.Controls.Add(grpTyping, 0, 2);

            page.Controls.Add(stack);
            return page;
        }

        private Panel BuildPhoneticTab()
        {
            var page = SuspendBox(new Panel { AutoScroll = true, Padding = SPad(8, 4, 8, 8) });
            var stack = SuspendBox(new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                ColumnCount = 1,
                RowCount = 3
            });
            stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            stack.Controls.Add(new Label
            {
                Text = T("注音設定", "注音设置", "Phonetic Settings"),
                Font = F(11.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 41, 59),
                AutoSize = true,
                UseMnemonic = false,
                Margin = SPad(4, 2, 4, 8)
            }, 0, 0);

            var grpLayout = SuspendBox(new WinFormsDpiHelper.WidthAwareGroupBox
            {
                Text = T("鍵盤與選字", "键盘与选字", "Keyboard && Selection"),
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = SPad(10, 6, 10, 10),
                Margin = SPad(2, 0, 2, 10)
            });
            var layoutGrid = SuspendBox(new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2 });
            layoutGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            layoutGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            _cmbBpmfLayout = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(220) };
            _cmbBpmfLayout.Items.AddRange(new object[]
            {
                new KeyValuePair<string, string>("Standard", T("標準鍵盤 (Standard)", "标准键盘 (Standard)", "Standard")),
                new KeyValuePair<string, string>("ETen", T("倚天鍵盤 (ETen)", "倚天键盘 (ETen)", "ETen")),
                new KeyValuePair<string, string>("Hsu", T("許氏鍵盤 (Hsu)", "许氏键盘 (Hsu)", "Hsu")),
                new KeyValuePair<string, string>("ETen26", T("倚天 26 鍵 (ETen26)", "倚天 26 键 (ETen26)", "ETen 26")),
                new KeyValuePair<string, string>("HanyuPinyin", T("漢語拼音 (Hanyu Pinyin)", "汉语拼音 (Hanyu Pinyin)", "Hanyu Pinyin"))
            });
            _cmbBpmfLayout.DisplayMember = "Value";
            AddRow(layoutGrid, T("好打注音鍵盤排列：", "好打注音键盘排列：", "Smart Phonetic Layout:"), _cmbBpmfLayout);

            _cmbTradBpmfLayout = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(220) };
            _cmbTradBpmfLayout.Items.AddRange(new object[]
            {
                new KeyValuePair<string, string>("Standard", T("標準鍵盤 (Standard)", "标准键盘 (Standard)", "Standard")),
                new KeyValuePair<string, string>("ETen", T("倚天鍵盤 (ETen)", "倚天键盘 (ETen)", "ETen")),
                new KeyValuePair<string, string>("Hsu", T("許氏鍵盤 (Hsu)", "许氏键盘 (Hsu)", "Hsu")),
                new KeyValuePair<string, string>("ETen26", T("倚天 26 鍵 (ETen26)", "倚天 26 键 (ETen26)", "ETen 26")),
                new KeyValuePair<string, string>("HanyuPinyin", T("漢語拼音 (Hanyu Pinyin)", "汉语拼音 (Hanyu Pinyin)", "Hanyu Pinyin"))
            });
            _cmbTradBpmfLayout.DisplayMember = "Value";
            AddRow(layoutGrid, T("傳統注音鍵盤排列：", "传统注音键盘排列：", "Traditional Phonetic Layout:"), _cmbTradBpmfLayout);

            _cmbSelKeys = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(220) };
            _cmbSelKeys.Items.AddRange(new object[] { "123456789", "1234567890", "12345678", "asdfghjkl;", "asdfghjkl", "asdfzxcvb" });
            AddRow(layoutGrid, T("選字按鍵：", "选字按键：", "Selection Keys:"), _cmbSelKeys);

            _numBufferSize = new NumericUpDown { Minimum = 4, Maximum = 40, Value = 15, Width = S(92) };
            AddRow(layoutGrid, T("緩衝區字數：", "缓冲区字数：", "Buffer Length:"), _numBufferSize);

            grpLayout.Controls.Add(layoutGrid);
            stack.Controls.Add(grpLayout, 0, 1);

            var grpTyping = SuspendBox(new WinFormsDpiHelper.WidthAwareGroupBox
            {
                Text = T("輸入行為", "输入行为", "Typing"),
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = SPad(10, 6, 10, 10),
                Margin = SPad(2, 0, 2, 6)
            });
            var typingGrid = SuspendBox(new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2 });
            typingGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            typingGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            _chkSpaceShowsCand = new CheckBox { Text = T("按空白鍵顯示候選字", "按空格键显示候选字", "Use Space to open candidate list."), AutoSize = true };
            AddRow(typingGrid, null, _chkSpaceShowsCand);

            _chkEscClears = new CheckBox { Text = T("按 Esc 清除整個組字區", "按 Esc 清除整个组字区", "Clear entire composing buffer with Esc."), AutoSize = true };
            AddRow(typingGrid, null, _chkEscClears);

            _chkShiftUppercase = new CheckBox { Text = T("按 Shift + 字母輸出大寫英文", "按 Shift + 字母输出大写英文", "Shift + Letter outputs uppercase English."), AutoSize = true };
            AddRow(typingGrid, null, _chkShiftUppercase);

            _chkMoveCursor = new CheckBox { Text = T("選字後自動將游標移至下一個字", "选字后自动将光标移至下一个字", "Move cursor forward after selecting a candidate."), AutoSize = true };
            AddRow(typingGrid, null, _chkMoveCursor);

            _chkBopomofoCorrection = new CheckBox { Text = T("啟用注音偏誤自動修正", "启用注音偏误自动修正", "Enable Bopomofo typo auto-correction."), AutoSize = true };
            AddRow(typingGrid, null, _chkBopomofoCorrection);

            _chkTradAllowNonBig5 = new CheckBox { Text = T("傳統注音允許輸出非 Big5 字集文字", "传统注音允许输出非 Big5 字符集文字", "Traditional Phonetic allows non-Big5 characters."), AutoSize = true };
            AddRow(typingGrid, null, _chkTradAllowNonBig5);

            grpTyping.Controls.Add(typingGrid);
            stack.Controls.Add(grpTyping, 0, 2);

            page.Controls.Add(stack);
            return page;
        }

        private Panel BuildCangjieSimplexTab()
        {
            var page = SuspendBox(new Panel { AutoScroll = true, Padding = SPad(8, 4, 8, 8) });
            var stack = SuspendBox(new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                ColumnCount = 1,
                RowCount = 5
            });
            stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            stack.Controls.Add(new Label
            {
                Text = T("倉頡與速成設定", "仓颉与速成设置", "Cangjie & Quick Settings"),
                Font = F(11.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 41, 59),
                AutoSize = true,
                UseMnemonic = false,
                Margin = SPad(4, 2, 4, 8)
            }, 0, 0);

            var genBar = SuspendBox(new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                ColumnCount = 2,
                RowCount = 1,
                Margin = SPad(4, 0, 4, 8)
            });
            genBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            genBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            genBar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _cmbCjGeneration = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(320) };
            _cmbCjGeneration.Items.AddRange(new object[]
            {
                new KeyValuePair<string, string>("5", T("香港五代（倉頡五代／速成五代）", "香港五代（仓颉五代／速成五代）", "Hong Kong Gen 5 (Cangjie 5 / Quick 5)")),
                new KeyValuePair<string, string>("3", T("經典三代（倉頡三代／速成三代）", "经典三代（仓颉三代／速成三代）", "Classic Gen 3 (Cangjie 3 / Quick 3)"))
            });
            _cmbCjGeneration.DisplayMember = "Value";
            _cmbCjGeneration.SelectedIndexChanged += (s, e) =>
            {
                if (_suppressDirty || _loadingCjSimplex) return;
                RebindCangjieSimplexGeneration(SelectedComboKey(_cmbCjGeneration, "5"));
            };
            AddRow(genBar, T("設定目標版本：", "设置目标版本：", "Configure Generation:"), _cmbCjGeneration);
            stack.Controls.Add(genBar, 0, 1);

            _grpCj = SuspendBox(new WinFormsDpiHelper.WidthAwareGroupBox
            {
                Text = T("倉頡五代（香港）", "仓颉五代（香港）", "Cangjie 5 (HK)"),
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = SPad(10, 6, 10, 10),
                Margin = SPad(2, 0, 2, 10)
            });
            var cjGrid = SuspendBox(new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2 });
            cjGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            cjGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            _chkCjCommitAtMax = new CheckBox { Text = T("打到字根最大長度時立刻組字", "打到字根最大长度时立刻组字", "Commit at maximum radical length."), AutoSize = true };
            _chkCjCommitAtMax.CheckedChanged += (s, e) =>
            {
                if (_loadingCjSimplex) return;
                MirrorCangjieBoolOption("ShouldCommitAtMaximumRadicalLength", _chkCjCommitAtMax.Checked);
            };
            AddRow(cjGrid, null, _chkCjCommitAtMax);

            _chkCjDynamicFreq = new CheckBox { Text = T("常用候選字置頂", "常用候选字置顶", "Put recently chosen candidates in front."), AutoSize = true };
            _chkCjDynamicFreq.CheckedChanged += (s, e) =>
            {
                if (_loadingCjSimplex) return;
                MirrorCangjieBoolOption("UseDynamicFrequency", _chkCjDynamicFreq.Checked);
            };
            AddRow(cjGrid, null, _chkCjDynamicFreq);

            _chkCjClearOnError = new CheckBox { Text = T("組字錯誤時清除字根", "组字错误时清除字根", "Clear reading buffer on composition error."), AutoSize = true };
            _chkCjClearOnError.CheckedChanged += (s, e) =>
            {
                if (_loadingCjSimplex) return;
                if (_chkCjClearOnError.Checked && _chkCjAutoCompose.Checked) _chkCjAutoCompose.Checked = false;
                MirrorCangjieBoolOption("ClearReadingBufferAtCompositionError", _chkCjClearOnError.Checked);
            };
            AddRow(cjGrid, null, _chkCjClearOnError);

            _chkCjAutoCompose = new CheckBox { Text = T("打字時同時組字", "打字时同时组字", "Auto compose on typing."), AutoSize = true };
            _chkCjAutoCompose.CheckedChanged += (s, e) =>
            {
                if (_loadingCjSimplex) return;
                if (_chkCjAutoCompose.Checked && _chkCjClearOnError.Checked) _chkCjClearOnError.Checked = false;
                MirrorCangjieBoolOption("ComposeWhileTyping", _chkCjAutoCompose.Checked);
            };
            AddRow(cjGrid, null, _chkCjAutoCompose);

            AddRow(cjGrid, null, new Label
            {
                Text = T("註：「組字錯誤時清除字根」與「打字時同時組字」不可同時勾選。", "注：“组字错误时清除字根”与“打字时同时组字”不可同时勾选。", "Note: \"Clear reading buffer on error\" and \"Auto compose\" cannot be enabled together."),
                ForeColor = SystemColors.GrayText,
                AutoSize = true,
                UseMnemonic = false,
                Dock = DockStyle.Fill
            });

            _chkCjWildcard = new CheckBox { Text = T("啟用萬用字元 (* / ?)", "启用通配符 (* / ?)", "Match wildcard (* / ?)"), AutoSize = true };
            _chkCjWildcard.CheckedChanged += (s, e) =>
            {
                if (_loadingCjSimplex) return;
                MirrorCangjieStringOption("MatchOneChar", _chkCjWildcard.Checked ? "?" : string.Empty);
                MirrorCangjieStringOption("MatchZeroOrMoreChar", _chkCjWildcard.Checked ? "*" : string.Empty);
            };
            AddRow(cjGrid, null, _chkCjWildcard);

            _cmbCjPunctStyle = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(280) };
            _cmbCjPunctStyle.Items.AddRange(new object[]
            {
                new KeyValuePair<string, string>("", T("使用全形標點符號", "使用全角标点符号", "Use full-width punctuations")),
                new KeyValuePair<string, string>("Punctuations-cj-mixedwidth-cin", T("半形標點（逗號與句號除外）", "半角标点（逗号与句号除外）", "Half-width except comma & period")),
                new KeyValuePair<string, string>("Punctuations-cj-halfwidth-cin", T("使用半形標點符號", "使用半角标点符号", "Use half-width punctuations"))
            });
            _cmbCjPunctStyle.DisplayMember = "Value";
            _cmbCjPunctStyle.SelectedIndexChanged += (s, e) =>
            {
                if (_loadingCjSimplex) return;
                MirrorCangjieStringOption("UseOverrideTable", SelectedComboKey(_cmbCjPunctStyle, string.Empty));
            };
            AddRow(cjGrid, T("標點符號樣式：", "标点符号样式：", "Punctuation Style:"), _cmbCjPunctStyle);

            _chkCjAllowNonBig5 = new CheckBox { Text = T("允許輸出非 Big5 字集文字", "允许输出非 Big5 字符集文字", "Allows non-Big5 characters."), AutoSize = true };
            _chkCjAllowNonBig5.CheckedChanged += (s, e) =>
            {
                if (_loadingCjSimplex) return;
                MirrorCangjieStringOption("UseCharactersSupportedByEncoding", _chkCjAllowNonBig5.Checked ? string.Empty : "BIG-5");
            };
            AddRow(cjGrid, null, _chkCjAllowNonBig5);

            _grpCj.Controls.Add(cjGrid);
            stack.Controls.Add(_grpCj, 0, 2);

            _grpSimplex = SuspendBox(new WinFormsDpiHelper.WidthAwareGroupBox
            {
                Text = T("速成五代（香港）", "速成五代（香港）", "Quick 5 (HK)"),
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = SPad(10, 6, 10, 10),
                Margin = SPad(2, 0, 2, 10)
            });
            var simGrid = SuspendBox(new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2 });
            simGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            simGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            _chkSimplexDynamicFreq = new CheckBox { Text = T("常用候選字置頂", "常用候选字置顶", "Put recently chosen candidates in front."), AutoSize = true };
            _chkSimplexDynamicFreq.CheckedChanged += (s, e) =>
            {
                if (_loadingCjSimplex) return;
                MirrorSimplexBoolOption("UseDynamicFrequency", _chkSimplexDynamicFreq.Checked);
            };
            AddRow(simGrid, null, _chkSimplexDynamicFreq);

            _chkSimplexSpaceFirst = new CheckBox { Text = T("空白鍵選第一字，第一選字鍵選第二字", "空白键选第一字，第一选字键选第二字", "Use Space as first candidate selection key."), AutoSize = true };
            _chkSimplexSpaceFirst.CheckedChanged += (s, e) =>
            {
                if (_loadingCjSimplex) return;
                MirrorSimplexBoolOption("UseSpaceAsFirstCandidateSelectionKey", _chkSimplexSpaceFirst.Checked);
            };
            AddRow(simGrid, null, _chkSimplexSpaceFirst);

            _chkSimplexClearOnError = new CheckBox { Text = T("組字錯誤時清除字根", "组字错误时清除字根", "Clear reading buffer on composition error."), AutoSize = true };
            _chkSimplexClearOnError.CheckedChanged += (s, e) =>
            {
                if (_loadingCjSimplex) return;
                if (_chkSimplexClearOnError.Checked && _chkSimplexAutoCompose.Checked) _chkSimplexAutoCompose.Checked = false;
                MirrorSimplexBoolOption("ClearReadingBufferAtCompositionError", _chkSimplexClearOnError.Checked);
            };
            AddRow(simGrid, null, _chkSimplexClearOnError);

            _chkSimplexAutoCompose = new CheckBox { Text = T("打字時同時組字", "打字时同时组字", "Auto compose on typing."), AutoSize = true };
            _chkSimplexAutoCompose.CheckedChanged += (s, e) =>
            {
                if (_loadingCjSimplex) return;
                if (_chkSimplexAutoCompose.Checked && _chkSimplexClearOnError.Checked) _chkSimplexClearOnError.Checked = false;
                MirrorSimplexBoolOption("ComposeWhileTyping", _chkSimplexAutoCompose.Checked);
            };
            AddRow(simGrid, null, _chkSimplexAutoCompose);

            AddRow(simGrid, null, new Label
            {
                Text = T("註：「組字錯誤時清除字根」與「打字時同時組字」不可同時勾選。", "注：“组字错误时清除字根”与“打字时同时组字”不可同时勾选。", "Note: \"Clear reading buffer on error\" and \"Auto compose\" cannot be enabled together."),
                ForeColor = SystemColors.GrayText,
                AutoSize = true,
                UseMnemonic = false,
                Dock = DockStyle.Fill
            });

            _chkSimplexAllowNonBig5 = new CheckBox { Text = T("允許輸出非 Big5 字集文字", "允许输出非 Big5 字符集文字", "Allows non-Big5 characters."), AutoSize = true };
            _chkSimplexAllowNonBig5.CheckedChanged += (s, e) =>
            {
                if (_loadingCjSimplex) return;
                MirrorSimplexStringOption("UseCharactersSupportedByEncoding", _chkSimplexAllowNonBig5.Checked ? string.Empty : "BIG-5");
            };
            AddRow(simGrid, null, _chkSimplexAllowNonBig5);

            _grpSimplex.Controls.Add(simGrid);
            stack.Controls.Add(_grpSimplex, 0, 3);

            var lnkGeneric = new LinkLabel
            {
                Text = T("在「通用」分頁管理五筆畫與自訂 .cin 表格 →", "在“通用”分页管理五笔画与自定义 .cin 码表 →", "Configure 5-Stroke & custom .cin tables in Generic →"),
                AutoSize = true,
                UseMnemonic = false,
                Dock = DockStyle.Fill,
                Margin = SPad(4, 2, 4, 4)
            };
            lnkGeneric.LinkClicked += (s, e) => SelectPage(_tabGeneric);
            stack.Controls.Add(lnkGeneric, 0, 4);

            page.Controls.Add(stack);
            return page;
        }

        private Panel BuildGenericTab()
        {
            var page = SuspendBox(new Panel());

            var outer = SuspendBox(new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 2,
                Padding = SPad(12)
            });
            outer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, WinFormsDpiHelper.ScaleF(248f, _dpiScale)));
            outer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            outer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            outer.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            var header = new Label
            {
                Text = T("通用輸入法設定", "通用输入法设置", "Generic Input Methods' Settings"),
                Font = F(11.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 41, 59),
                AutoSize = true,
                UseMnemonic = false,
                Margin = SPad(0, 0, 0, 10)
            };
            outer.SetColumnSpan(header, 2);
            outer.Controls.Add(header, 0, 0);

            // Left pane: module list + Import / Remove buttons
            var leftPanel = SuspendBox(new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 2,
                Margin = SPad(0, 0, 12, 0)
            });
            leftPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            leftPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            leftPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            _lstGenericModules = new ListBox
            {
                Dock = DockStyle.Fill,
                IntegralHeight = false
            };
            _lstGenericModules.SelectedIndexChanged += OnGenericModuleSelectedIndexChanged;
            leftPanel.Controls.Add(_lstGenericModules, 0, 0);

            var leftButtons = SuspendBox(new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                Margin = new Padding(0),
                Padding = SPad(0, 6, 0, 0),
                WrapContents = false
            });
            _btnGenericImport = new Button
            {
                Text = T("匯入 .cin...", "导入 .cin...", "Import .cin..."),
                AutoSize = true,
                MinimumSize = SSize(102, 30),
                Padding = SPad(6, 2, 6, 2)
            };
            _btnGenericImport.Click += (s, e) => InstallCinDialog();

            _btnGenericRemove = new Button
            {
                Text = T("移除", "移除", "Remove"),
                AutoSize = true,
                MinimumSize = SSize(76, 30),
                Padding = SPad(6, 2, 6, 2)
            };
            _btnGenericRemove.Click += (s, e) => RemoveSelectedGenericCinDialog();

            leftButtons.Controls.Add(_btnGenericImport);
            leftButtons.Controls.Add(_btnGenericRemove);
            leftPanel.Controls.Add(leftButtons, 0, 1);
            outer.Controls.Add(leftPanel, 0, 1);

            // Right pane: per-module Generic settings matching Screenshot 2
            var rightScroll = SuspendBox(new Panel
            {
                Dock = DockStyle.Fill,
                AutoScroll = true,
                Margin = new Padding(0)
            });
            var rightPanel = SuspendBox(new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                ColumnCount = 1,
                RowCount = 5
            });
            rightPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            rightPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            rightPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            rightPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            rightPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            rightPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            _lblGenericTitle = new Label
            {
                Text = string.Empty,
                Font = F(10.5f, FontStyle.Bold),
                AutoSize = true,
                UseMnemonic = false,
                Dock = DockStyle.Fill,
                Margin = SPad(2, 0, 0, 2)
            };
            rightPanel.Controls.Add(_lblGenericTitle, 0, 0);

            _lblGenericSubtitle = new Label
            {
                Text = string.Empty,
                ForeColor = SystemColors.GrayText,
                AutoSize = true,
                UseMnemonic = false,
                Dock = DockStyle.Fill,
                Margin = SPad(2, 0, 0, 8)
            };
            rightPanel.Controls.Add(_lblGenericSubtitle, 0, 1);

            // Group 1: Basic
            _grpGenBasic = SuspendBox(new WinFormsDpiHelper.WidthAwareGroupBox
            {
                Text = T("一般設定", "基本设置", "Basic"),
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = SPad(10, 6, 10, 10),
                Margin = SPad(0, 0, 0, 8)
            });
            var basicFlow = SuspendBox(new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                WrapContents = false
            });
            basicFlow.Controls.Add(new Label
            {
                Text = T("字根組合最大長度：", "字根组合最大长度：", "Maximum radical length:"),
                AutoSize = true,
                UseMnemonic = false,
                Padding = SPad(0, 5, 8, 0)
            });
            _numGenMaxLen = new NumericUpDown
            {
                Minimum = 1,
                Maximum = 100,
                Value = 20,
                Width = S(80)
            };
            _numGenMaxLen.ValueChanged += OnGenericOptionChanged;
            basicFlow.Controls.Add(_numGenMaxLen);
            _grpGenBasic.Controls.Add(basicFlow);
            rightPanel.Controls.Add(_grpGenBasic, 0, 2);

            // Group 2: When Typing
            _grpGenTyping = SuspendBox(new WinFormsDpiHelper.WidthAwareGroupBox
            {
                Text = T("打字功能", "打字功能", "When Typing"),
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = SPad(10, 6, 10, 10),
                Margin = SPad(0, 0, 0, 8)
            });
            var typingLayout = SuspendBox(new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                ColumnCount = 1,
                RowCount = 6
            });
            typingLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            typingLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            typingLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            typingLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            typingLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            typingLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            typingLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _chkGenCommitAtMax = new CheckBox
            {
                Text = T("打到字根最大長度時立刻組字", "打到字根最大长度时立刻组字", "Should commit at maximum radical length."),
                AutoSize = true,
                Margin = SPad(2, 3, 2, 3)
            };
            _chkGenDynamicFreq = new CheckBox
            {
                Text = T("使用動態字頻調整（最近選擇的候選字置頂）", "使用动态字频调整（最近选择的候选字置顶）", "Put recently chosen candidates in front."),
                AutoSize = true,
                Margin = SPad(2, 3, 2, 3)
            };
            _chkGenClearOnError = new CheckBox
            {
                Text = T("組字錯誤時清除字根", "组字错误时清除字根", "Clear reading buffer at composition error."),
                AutoSize = true,
                Margin = SPad(2, 3, 2, 3)
            };
            _chkGenAutoCompose = new CheckBox
            {
                Text = T("打字時同時組字", "打字时同时组字", "Auto compose on typing."),
                AutoSize = true,
                Margin = SPad(2, 3, 2, 3)
            };
            _chkGenSpaceFirst = new CheckBox
            {
                Text = T("空白鍵選第一字，第一選字鍵選第二字", "空白键选第一字，第一选字键选第二字", "Use space as first candidate selection key."),
                AutoSize = true,
                Margin = SPad(2, 3, 2, 3)
            };

            _chkGenCommitAtMax.CheckedChanged += OnGenericOptionChanged;
            _chkGenDynamicFreq.CheckedChanged += OnGenericOptionChanged;
            _chkGenClearOnError.CheckedChanged += (s, e) =>
            {
                if (_loadingGenericPane) return;
                if (_chkGenClearOnError.Checked && _chkGenAutoCompose.Checked)
                {
                    _chkGenAutoCompose.Checked = false;
                }
                CommitActiveGenericControlsToDoc();
            };
            _chkGenAutoCompose.CheckedChanged += (s, e) =>
            {
                if (_loadingGenericPane) return;
                if (_chkGenAutoCompose.Checked && _chkGenClearOnError.Checked)
                {
                    _chkGenClearOnError.Checked = false;
                }
                CommitActiveGenericControlsToDoc();
            };
            _chkGenSpaceFirst.CheckedChanged += OnGenericOptionChanged;

            typingLayout.Controls.Add(_chkGenCommitAtMax, 0, 0);
            typingLayout.Controls.Add(_chkGenDynamicFreq, 0, 1);
            typingLayout.Controls.Add(_chkGenClearOnError, 0, 2);
            typingLayout.Controls.Add(_chkGenAutoCompose, 0, 3);
            typingLayout.Controls.Add(_chkGenSpaceFirst, 0, 4);
            typingLayout.Controls.Add(new Label
            {
                Text = T("註：「組字錯誤時清除字根」與「打字時同時組字」不可同時勾選。", "注：“组字错误时清除字根”与“打字时同时组字”不可同时勾选。", "Note: \"Clear on error\" and \"Auto compose\" cannot be enabled together."),
                ForeColor = SystemColors.GrayText,
                AutoSize = true,
                UseMnemonic = false,
                Dock = DockStyle.Fill,
                Margin = SPad(2, 2, 2, 2)
            }, 0, 5);
            _grpGenTyping.Controls.Add(typingLayout);
            rightPanel.Controls.Add(_grpGenTyping, 0, 3);

            // Group 3: Wildcard
            _grpGenWildcard = SuspendBox(new WinFormsDpiHelper.WidthAwareGroupBox
            {
                Text = T("萬用字元", "万用字元", "Wildcard"),
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = SPad(10, 6, 10, 10)
            });
            var wcGrid = SuspendBox(new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                ColumnCount = 2,
                RowCount = 2
            });
            wcGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            wcGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            wcGrid.Controls.Add(new Label
            {
                Text = T("單一長度萬用字元：", "单一长度万用字元：", "Match one char:"),
                AutoSize = true,
                UseMnemonic = false,
                Anchor = AnchorStyles.Left,
                Margin = SPad(2, 6, 10, 6)
            }, 0, 0);
            _txtGenMatchOne = new TextBox { MaxLength = 1, Width = S(56), Margin = SPad(2, 3, 2, 3) };
            _txtGenMatchOne.MouseDown += (s, e) => _txtGenMatchOne.SelectAll();
            _txtGenMatchOne.TextChanged += OnGenericOptionChanged;
            wcGrid.Controls.Add(_txtGenMatchOne, 1, 0);

            wcGrid.Controls.Add(new Label
            {
                Text = T("不限長度萬用字元：", "不限长度万用字元：", "Match zero or more:"),
                AutoSize = true,
                UseMnemonic = false,
                Anchor = AnchorStyles.Left,
                Margin = SPad(2, 6, 10, 6)
            }, 0, 1);
            _txtGenMatchMore = new TextBox { MaxLength = 1, Width = S(56), Margin = SPad(2, 3, 2, 3) };
            _txtGenMatchMore.MouseDown += (s, e) => _txtGenMatchMore.SelectAll();
            _txtGenMatchMore.TextChanged += OnGenericOptionChanged;
            wcGrid.Controls.Add(_txtGenMatchMore, 1, 1);

            _grpGenWildcard.Controls.Add(wcGrid);
            rightPanel.Controls.Add(_grpGenWildcard, 0, 4);

            rightScroll.Controls.Add(rightPanel);
            outer.Controls.Add(rightScroll, 1, 1);
            page.Controls.Add(outer);
            return page;
        }

        private ComboBox CreateCandidateColorCombo()
        {
            var cmb = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(160) };
            cmb.Items.AddRange(new object[]
            {
                new KeyValuePair<string, string>("", T("跟隨主題預設", "跟随主题默认", "Theme Default")),
                new KeyValuePair<string, string>("Purple", T("紫色 (Purple)", "紫色 (Purple)", "Purple")),
                new KeyValuePair<string, string>("Blue", T("藍色 (Blue)", "蓝色 (Blue)", "Blue")),
                new KeyValuePair<string, string>("Green", T("綠色 (Green)", "绿色 (Green)", "Green")),
                new KeyValuePair<string, string>("Red", T("紅色 (Red)", "红色 (Red)", "Red")),
                new KeyValuePair<string, string>("Orange", T("橙色 (Orange)", "橙色 (Orange)", "Orange")),
                new KeyValuePair<string, string>("Yellow", T("黃色 (Yellow)", "黄色 (Yellow)", "Yellow")),
                new KeyValuePair<string, string>("Black", T("黑色 (Black)", "黑色 (Black)", "Black")),
                new KeyValuePair<string, string>("DarkGray", T("深灰 (DarkGray)", "深灰 (DarkGray)", "Dark Gray")),
                new KeyValuePair<string, string>("LightGray", T("淺灰 (LightGray)", "浅灰 (LightGray)", "Light Gray")),
                new KeyValuePair<string, string>("White", T("白色 (White)", "白色 (White)", "White"))
            });
            cmb.DisplayMember = "Value";
            return cmb;
        }

        private Panel BuildAppearanceTab()
        {
            var page = SuspendBox(new Panel { AutoScroll = true, Padding = SPad(8, 2, 8, 4) });
            var stack = SuspendBox(new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                ColumnCount = 1,
                RowCount = 3
            });
            stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            stack.Controls.Add(new Label
            {
                Text = T("外觀與音效設定", "外观与音效设置", "Appearance & Feedback"),
                Font = F(11.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 41, 59),
                AutoSize = true,
                UseMnemonic = false,
                Margin = SPad(4, 1, 4, 4)
            }, 0, 0);

            var grpStyle = SuspendBox(new WinFormsDpiHelper.WidthAwareGroupBox
            {
                Text = T("候選字視窗與提示音", "候选字窗口与提示音", "Candidate Window && Alert Sound"),
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = SPad(10, 4, 10, 6),
                Margin = SPad(2, 0, 2, 6)
            });
            var grid = SuspendBox(new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2 });
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            _cmbCandOrientation = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(240) };
            _cmbCandOrientation.Items.AddRange(new object[]
            {
                new KeyValuePair<string, string>("vertical", T("直式候選窗 (經典 KeyKey)", "竖式候选窗 (经典 KeyKey)", "Vertical (Classic KeyKey)")),
                new KeyValuePair<string, string>("horizontal", T("橫式候選窗 (Windows 11)", "横式候选窗 (Windows 11)", "Horizontal (Modern Win11)"))
            });
            _cmbCandOrientation.DisplayMember = "Value";
            AddRow(grid, T("候選字排列方向：", "候选字排列方向：", "Candidate Layout:"), _cmbCandOrientation);

            _cmbTheme = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(240) };
            _cmbTheme.Items.AddRange(new object[]
            {
                new KeyValuePair<string, string>("Auto", T("跟隨 Windows 11 系統主題", "跟随 Windows 11 系统主题", "Follow Windows 11 System Theme")),
                new KeyValuePair<string, string>("Dark", T("深色 Fluent 主題", "深色 Fluent 主题", "Dark Fluent")),
                new KeyValuePair<string, string>("Light", T("淺色 Fluent 主題", "浅色 Fluent 主题", "Light Fluent")),
                new KeyValuePair<string, string>("Classic", T("經典 KeyKey 紫黑主題", "经典 KeyKey 紫黑主题", "Classic KeyKey Purple Dark"))
            });
            _cmbTheme.DisplayMember = "Value";
            AddRow(grid, T("候選窗配色主題：", "候选窗配色主题：", "Candidate Theme:"), _cmbTheme);

            _numFontSize = new NumericUpDown { Minimum = 11, Maximum = 28, Value = 14, Width = S(92) };
            AddRow(grid, T("候選字體大小 (pt)：", "候选字体大小 (pt)：", "Candidate Font Size (pt):"), _numFontSize);

            _cmbHighlightColor = CreateCandidateColorCombo();
            AddRow(grid, T("選取反白色彩：", "选中高亮色彩：", "Text Highlight:"), _cmbHighlightColor);

            _cmbCandBgColor = CreateCandidateColorCombo();
            AddRow(grid, T("候選窗背景色彩：", "候选窗背景色彩：", "Background:"), _cmbCandBgColor);

            _cmbCandTextColor = CreateCandidateColorCombo();
            AddRow(grid, T("候選字文字色彩：", "候选字文字色彩：", "Text Color:"), _cmbCandTextColor);

            _chkShowFloatingBar = new CheckBox
            {
                Text = T("顯示桌面浮動語言列（切換輸入法、中／英、全／半形與設定）", "显示桌面浮动语言栏（切换输入法、中／英、全／半角与设置）", "Show desktop floating language bar (IM, width, settings)."),
                AutoSize = true
            };
            AddRow(grid, null, _chkShowFloatingBar);

            _chkTransparentBar = new CheckBox
            {
                Text = T("使用半透明浮動語言列（游標移上時恢復不透明）", "使用半透明浮动语言栏（鼠标悬停时恢复不透明）", "Use transparent status bar (opaque on hover)."),
                AutoSize = true
            };
            AddRow(grid, null, _chkTransparentBar);

            _chkFloatingInputBuffer = new CheckBox
            {
                Text = T("一律使用浮動組字視窗（不支援內嵌組字時會自動啟用）", "始终使用浮动组字窗口（不支持内嵌组字时会自动启用）", "Always use floating reading buffer (auto-fallback when unsupported)."),
                AutoSize = true
            };
            AddRow(grid, null, _chkFloatingInputBuffer);

            _chkKeyboardFollowCursor = new CheckBox
            {
                Text = T("螢幕標點符號鍵盤跟隨游標位置 (Ctrl + Alt + ,)", "屏幕标点符号键盘跟随光标位置 (Ctrl + Alt + ,)", "Screen punctuation keyboard follows cursor position (Ctrl + Alt + ,)."),
                AutoSize = true
            };
            AddRow(grid, null, _chkKeyboardFollowCursor);

            _chkPlayErrorSound = new CheckBox
            {
                Text = T("打字錯誤或組字無效時發出提示音", "打字错误或组字无效时发出提示音", "Play alert sound on typing error."),
                AutoSize = true
            };
            AddRow(grid, null, _chkPlayErrorSound);

            grpStyle.Controls.Add(grid);
            stack.Controls.Add(grpStyle, 0, 1);

            var grpPreview = SuspendBox(new WinFormsDpiHelper.WidthAwareGroupBox
            {
                Text = T("即時候選字視窗預覽", "实时候选字窗口预览", "Live Candidate Window Preview"),
                Dock = DockStyle.Top,
                Height = S(162),
                Padding = SPad(10, 4, 10, 6),
                Margin = SPad(2, 0, 2, 4)
            });
            _previewPanel = new CandidatePreviewPanel
            {
                Dock = DockStyle.Fill,
                GetThemeMode = () => SelectedComboKey(_cmbTheme, "Auto"),
                GetHorizontal = () => string.Equals(SelectedComboKey(_cmbCandOrientation, "vertical"), "horizontal", StringComparison.Ordinal),
                GetFontSize = () => (int)_numFontSize.Value,
                GetDpiScale = () => _dpiScale,
                GetHighlightColor = () => SelectedComboKey(_cmbHighlightColor, ""),
                GetBackgroundColor = () => SelectedComboKey(_cmbCandBgColor, ""),
                GetTextColor = () => SelectedComboKey(_cmbCandTextColor, "")
            };
            _cmbCandOrientation.SelectedIndexChanged += (s, e) => _previewPanel.Invalidate();
            _cmbTheme.SelectedIndexChanged += (s, e) => _previewPanel.Invalidate();
            _numFontSize.ValueChanged += (s, e) => _previewPanel.Invalidate();
            _cmbHighlightColor.SelectedIndexChanged += (s, e) => _previewPanel.Invalidate();
            _cmbCandBgColor.SelectedIndexChanged += (s, e) => _previewPanel.Invalidate();
            _cmbCandTextColor.SelectedIndexChanged += (s, e) => _previewPanel.Invalidate();
            grpPreview.Controls.Add(_previewPanel);
            stack.Controls.Add(grpPreview, 0, 2);

            page.Controls.Add(stack);
            return page;
        }

        private Panel BuildPhrasesTab()
        {
            var page = SuspendBox(new Panel { Padding = SPad(8, 4, 8, 8) });
            var layout = SuspendBox(new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 5,
                Padding = SPad(4)
            });
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            layout.Controls.Add(new Label
            {
                Text = T("個人詞庫", "个人词库", "User Phrases"),
                Font = F(11.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 41, 59),
                AutoSize = true,
                UseMnemonic = false,
                Margin = SPad(2, 2, 2, 8)
            }, 0, 0);

            var topBar = SuspendBox(new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, RowCount = 2, Margin = SPad(0, 0, 0, 6) });
            topBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            topBar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            topBar.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var searchRow = SuspendBox(new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, RowCount = 1, Margin = SPad(0, 0, 0, 4) });
            searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            searchRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            searchRow.Controls.Add(new Label { Text = T("搜尋：", "搜索：", "Filter:"), AutoSize = true, UseMnemonic = false, Anchor = AnchorStyles.Left, Margin = SPad(2, 4, 6, 2) }, 0, 0);
            _txtPhraseFilter = new TextBox { Dock = DockStyle.Fill, Margin = SPad(0, 2, 8, 2) };
            _txtPhraseFilter.TextChanged += (s, e) => { if (_activeLayoutBatch != null) return; RefreshPhraseGrid(); };
            searchRow.Controls.Add(_txtPhraseFilter, 1, 0);
            _lblPhraseCount = new Label { AutoSize = true, UseMnemonic = false, Anchor = AnchorStyles.Left, ForeColor = Color.FromArgb(100, 116, 139), Margin = SPad(2, 4, 4, 2) };
            searchRow.Controls.Add(_lblPhraseCount, 2, 0);
            topBar.Controls.Add(searchRow, 0, 0);

            var toolsFlow = SuspendBox(new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = new Padding(0) });
            var btnEdit = new Button { Text = T("編輯...", "编辑...", "Edit..."), AutoSize = true, MinimumSize = SSize(66, 28), Padding = SPad(5, 2, 5, 2) };
            var btnImport = new Button { Text = T("匯入...", "导入...", "Import..."), AutoSize = true, MinimumSize = SSize(68, 28), Padding = SPad(5, 2, 5, 2) };
            var btnExport = new Button { Text = T("匯出...", "导出...", "Export..."), AutoSize = true, MinimumSize = SSize(68, 28), Padding = SPad(5, 2, 5, 2) };
            var btnExclusions = new Button { Text = T("排斥詞...", "排斥词...", "Excluded..."), AutoSize = true, MinimumSize = SSize(82, 28), Padding = SPad(5, 2, 5, 2) };
            var btnCanned = new Button { Text = T("常用文字...", "常用文字...", "Snippets..."), AutoSize = true, MinimumSize = SSize(82, 28), Padding = SPad(5, 2, 5, 2) };
            btnEdit.Click += (s, e) => ShowEditPhraseDialog();
            btnImport.Click += (s, e) => ImportPhrases();
            btnExport.Click += (s, e) => ExportPhrases();
            btnExclusions.Click += (s, e) => ShowExcludedPhrasesDialog();
            btnCanned.Click += (s, e) => SelectPage(_tabSnippets);
            toolsFlow.Controls.Add(btnEdit);
            toolsFlow.Controls.Add(btnImport);
            toolsFlow.Controls.Add(btnExport);
            toolsFlow.Controls.Add(btnExclusions);
            toolsFlow.Controls.Add(btnCanned);
            topBar.Controls.Add(toolsFlow, 0, 1);
            layout.Controls.Add(topBar, 0, 1);

            _lblPhraseStatus = new Label
            {
                AutoSize = true,
                UseMnemonic = false,
                Dock = DockStyle.Fill,
                ForeColor = Color.DarkRed,
                Visible = false,
                Padding = SPad(2, 2, 2, 4)
            };
            layout.Controls.Add(_lblPhraseStatus, 0, 2);

            _phraseGrid = new DataGridView
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
                MultiSelect = false,
                BackgroundColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle,
                RowHeadersVisible = false,
                EnableHeadersVisualStyles = false,
                GridColor = Color.FromArgb(226, 232, 240),
                ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single,
                ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
                {
                    BackColor = Color.FromArgb(241, 245, 249),
                    ForeColor = Color.FromArgb(30, 41, 59),
                    Font = F(9.0f, FontStyle.Bold),
                    SelectionBackColor = Color.FromArgb(241, 245, 249),
                    SelectionForeColor = Color.FromArgb(30, 41, 59)
                },
                DefaultCellStyle = new DataGridViewCellStyle
                {
                    SelectionBackColor = Color.FromArgb(219, 234, 254),
                    SelectionForeColor = Color.FromArgb(15, 23, 42)
                }
            };
            _phraseGrid.RowTemplate.Height = Math.Max(24, S(28));
            _phraseGrid.Columns.Add("Phrase", T("詞彙", "词汇", "Phrase"));
            _phraseGrid.Columns.Add("Reading", T("讀音", "读音", "Reading"));
            _phraseGrid.CellDoubleClick += (s, e) =>
            {
                if (e.RowIndex >= 0)
                {
                    ShowEditPhraseDialog();
                }
            };
            _phraseGrid.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Delete && _phraseGrid.SelectedRows.Count > 0)
                {
                    DeleteSelectedPhrase();
                    e.Handled = true;
                }
                else if (e.KeyCode == Keys.Enter && _phraseGrid.SelectedRows.Count > 0)
                {
                    ShowEditPhraseDialog();
                    e.Handled = true;
                }
                else if (e.Control && e.KeyCode == Keys.C && _phraseGrid.SelectedRows.Count > 0)
                {
                    DataGridViewRow row = _phraseGrid.SelectedRows[0];
                    string phraseText = Convert.ToString(row.Cells[0].Value) ?? string.Empty;
                    string readingText = Convert.ToString(row.Cells[1].Value) ?? string.Empty;
                    if (!string.IsNullOrEmpty(phraseText))
                    {
                        try { Clipboard.SetText(phraseText + "\t" + readingText); } catch { }
                    }
                    e.Handled = true;
                }
            };
            EnableDoubleBuffering(_phraseGrid);
            layout.Controls.Add(_phraseGrid, 0, 3);

            var grpAdd = SuspendBox(new WinFormsDpiHelper.WidthAwareGroupBox
            {
                Text = T("新增詞彙", "新增词汇", "Add Phrase"),
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = SPad(8, 4, 8, 8),
                Margin = SPad(0, 8, 0, 0)
            });
            var addBar = SuspendBox(new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                ColumnCount = 7,
                RowCount = 1,
                Margin = new Padding(0)
            });
            addBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            addBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38f));
            addBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            addBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62f));
            addBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            addBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            addBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            addBar.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            _txtNewPhrase = new TextBox { Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = SPad(0, 3, 8, 3) };
            _txtNewReading = new TextBox { Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = SPad(0, 3, 8, 3) };
            _cmbPhraseReadingMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(96), Anchor = AnchorStyles.Left, Margin = SPad(0, 3, 8, 3) };
            _cmbPhraseReadingMode.Items.AddRange(new object[]
            {
                new KeyValuePair<string, string>("Cantonese", T("粵語", "粤语", "Cantonese")),
                new KeyValuePair<string, string>("Bopomofo", T("注音", "注音", "Bopomofo"))
            });
            _cmbPhraseReadingMode.DisplayMember = "Value";
            _cmbPhraseReadingMode.SelectedIndex = 0;

            _txtNewPhrase.TextChanged += (s, e) =>
            {
                if (_autoFillingReading) return;
                if (string.IsNullOrWhiteSpace(_txtNewPhrase.Text))
                {
                    _userEditedReading = false;
                    _autoFilledCantoScheme = null;
                    _autoFillingReading = true;
                    try { _txtNewReading.Clear(); }
                    finally { _autoFillingReading = false; }
                    return;
                }
                if (!_userEditedReading)
                {
                    AutoFillReadingsSilent();
                }
            };
            _txtNewReading.TextChanged += (s, e) =>
            {
                if (!_autoFillingReading)
                {
                    _userEditedReading = !string.IsNullOrWhiteSpace(_txtNewReading.Text);
                    if (_userEditedReading)
                    {
                        _autoFilledCantoScheme = null;
                    }
                }
            };
            _cmbPhraseReadingMode.SelectedIndexChanged += (s, e) =>
            {
                if (_autoFillingReading) return;
                _userEditedReading = false;
                if (!string.IsNullOrWhiteSpace(_txtNewPhrase.Text))
                {
                    AutoFillReadingsSilent();
                }
            };

            var btnAdd = new Button { Text = T("新增", "新增", "Add"), AutoSize = true, MinimumSize = SSize(72, 28), Padding = SPad(6, 2, 6, 2), Margin = SPad(0, 2, 6, 2), Anchor = AnchorStyles.Left };
            var btnDelete = new Button { Text = T("刪除選取", "删除选中", "Delete"), AutoSize = true, MinimumSize = SSize(86, 28), Padding = SPad(6, 2, 6, 2), Margin = SPad(0, 2, 0, 2), Anchor = AnchorStyles.Left };
            btnAdd.Click += (s, e) => AddUserPhrase();
            btnDelete.Click += (s, e) => DeleteSelectedPhrase();

            addBar.Controls.Add(new Label { Text = T("詞彙：", "词汇：", "Phrase:"), AutoSize = true, UseMnemonic = false, Anchor = AnchorStyles.Left, Margin = SPad(2, 0, 4, 0) }, 0, 0);
            addBar.Controls.Add(_txtNewPhrase, 1, 0);
            addBar.Controls.Add(new Label { Text = T("讀音：", "读音：", "Reading:"), AutoSize = true, UseMnemonic = false, Anchor = AnchorStyles.Left, Margin = SPad(0, 0, 4, 0) }, 2, 0);
            addBar.Controls.Add(_txtNewReading, 3, 0);
            addBar.Controls.Add(_cmbPhraseReadingMode, 4, 0);
            addBar.Controls.Add(btnAdd, 5, 0);
            addBar.Controls.Add(btnDelete, 6, 0);
            grpAdd.Controls.Add(addBar);
            layout.Controls.Add(grpAdd, 0, 4);

            page.Controls.Add(layout);
            return page;
        }

        private Panel BuildSnippetsTab()
        {
            var page = SuspendBox(new Panel { Padding = SPad(8, 4, 8, 8) });
            var outer = SuspendBox(new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 2,
                Padding = SPad(4)
            });
            outer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42f));
            outer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58f));
            outer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            outer.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            var header = new Label
            {
                Text = T("符號與常用文字  (Ctrl + Alt + .)", "符号与常用文字  (Ctrl + Alt + .)", "Symbols & Snippets  (Ctrl + Alt + .)"),
                Font = F(11.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 41, 59),
                AutoSize = true,
                UseMnemonic = false,
                Margin = SPad(2, 2, 2, 8)
            };
            outer.SetColumnSpan(header, 2);
            outer.Controls.Add(header, 0, 0);

            var grpCat = SuspendBox(new WinFormsDpiHelper.WidthAwareGroupBox
            {
                Text = T("分類", "分类", "Categories"),
                Dock = DockStyle.Fill,
                Padding = SPad(8, 6, 8, 8),
                Margin = SPad(2, 0, 6, 2)
            });
            var left = SuspendBox(new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 });
            left.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            left.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            left.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            _lstSnippetCategories = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false };
            _lstSnippetCategories.SelectedIndexChanged += (s, e) => RefreshSelectedSnippetCategory();
            left.Controls.Add(_lstSnippetCategories, 0, 0);

            _chkSnippetButtonGrid = new CheckBox
            {
                Text = T("以符號格排列", "以符号格排列", "Show as symbol grid"),
                AutoSize = true,
                Margin = SPad(2, 4, 2, 4)
            };
            _chkSnippetButtonGrid.CheckedChanged += (s, e) =>
            {
                if (_loadingSnippetPane) return;
                var cat = _lstSnippetCategories.SelectedItem as CannedCategoryEntry;
                if (cat != null && !cat.IsBuiltIn)
                {
                    cat.IsButtonList = _chkSnippetButtonGrid.Checked;
                    _userCannedDirty = true;
                }
            };
            left.Controls.Add(_chkSnippetButtonGrid, 0, 1);

            var catBar = SuspendBox(new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                ColumnCount = 1,
                RowCount = 2,
                Margin = new Padding(0)
            });
            catBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            catBar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            catBar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _txtNewSnippetCategory = new TextBox { Dock = DockStyle.Fill, Margin = SPad(0, 2, 0, 4) };
            var catBtns = SuspendBox(new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = new Padding(0) });
            var btnAddCat = new Button { Text = T("新增", "新增", "Add"), AutoSize = true, MinimumSize = SSize(60, 28), Padding = SPad(6, 2, 6, 2), Margin = SPad(0, 0, 6, 0) };
            _btnSnippetRemCat = new Button { Text = T("刪除", "删除", "Remove"), AutoSize = true, MinimumSize = SSize(68, 28), Padding = SPad(6, 2, 6, 2), Margin = new Padding(0) };
            btnAddCat.Click += (s, e) => AddSnippetCategory();
            _btnSnippetRemCat.Click += (s, e) => RemoveSelectedSnippetCategory();
            catBtns.Controls.Add(btnAddCat);
            catBtns.Controls.Add(_btnSnippetRemCat);
            catBar.Controls.Add(_txtNewSnippetCategory, 0, 0);
            catBar.Controls.Add(catBtns, 0, 1);
            left.Controls.Add(catBar, 0, 2);
            grpCat.Controls.Add(left);
            outer.Controls.Add(grpCat, 0, 1);

            var grpItems = SuspendBox(new WinFormsDpiHelper.WidthAwareGroupBox
            {
                Text = T("項目", "项目", "Items"),
                Dock = DockStyle.Fill,
                Padding = SPad(8, 6, 8, 8),
                Margin = SPad(6, 0, 2, 2)
            });
            var right = SuspendBox(new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 });
            right.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            right.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            _lstSnippetItems = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false };
            right.Controls.Add(_lstSnippetItems, 0, 0);

            var itemBar = SuspendBox(new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                ColumnCount = 1,
                RowCount = 2,
                Margin = new Padding(0)
            });
            itemBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            itemBar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            itemBar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _txtNewSnippetItem = new TextBox { Dock = DockStyle.Fill, Margin = SPad(0, 2, 0, 4) };
            var itemBtns = SuspendBox(new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = new Padding(0) });
            _btnSnippetAddItem = new Button { Text = T("新增", "新增", "Add"), AutoSize = true, MinimumSize = SSize(60, 28), Padding = SPad(6, 2, 6, 2), Margin = SPad(0, 0, 6, 0) };
            _btnSnippetDelItem = new Button { Text = T("刪除", "删除", "Delete"), AutoSize = true, MinimumSize = SSize(64, 28), Padding = SPad(6, 2, 6, 2), Margin = SPad(0, 0, 6, 0) };
            _btnSnippetUpItem = new Button { Text = T("上移", "上移", "Up"), AutoSize = true, MinimumSize = SSize(56, 28), Padding = SPad(6, 2, 6, 2), Margin = SPad(0, 0, 6, 0) };
            _btnSnippetDnItem = new Button { Text = T("下移", "下移", "Down"), AutoSize = true, MinimumSize = SSize(60, 28), Padding = SPad(6, 2, 6, 2), Margin = new Padding(0) };
            _btnSnippetAddItem.Click += (s, e) => AddSnippetItem();
            _btnSnippetDelItem.Click += (s, e) => RemoveSelectedSnippetItem();
            _btnSnippetUpItem.Click += (s, e) => MoveSelectedSnippetItem(-1);
            _btnSnippetDnItem.Click += (s, e) => MoveSelectedSnippetItem(1);
            itemBtns.Controls.Add(_btnSnippetAddItem);
            itemBtns.Controls.Add(_btnSnippetDelItem);
            itemBtns.Controls.Add(_btnSnippetUpItem);
            itemBtns.Controls.Add(_btnSnippetDnItem);
            itemBar.Controls.Add(_txtNewSnippetItem, 0, 0);
            itemBar.Controls.Add(itemBtns, 0, 1);
            right.Controls.Add(itemBar, 0, 1);
            grpItems.Controls.Add(right);
            outer.Controls.Add(grpItems, 1, 1);

            page.Controls.Add(outer);
            return page;
        }

        private static readonly Dictionary<string, string> s_builtInCannedCache = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, string[]> s_charReadingsCache = new Dictionary<string, string[]>(StringComparer.Ordinal);

        private string[] LookupCharReadingsCached(string query)
        {
            if (string.IsNullOrEmpty(_systemDbPath) || string.IsNullOrEmpty(query) || !File.Exists(_systemDbPath))
            {
                return new string[0];
            }
            string cacheKey = _systemDbPath + "|" + query;
            string[] cached;
            if (s_charReadingsCache.TryGetValue(cacheKey, out cached))
            {
                return cached;
            }
            string[] fetched = PhraseNative.LookupReadingsForChar(_systemDbPath, query) ?? new string[0];
            s_charReadingsCache[cacheKey] = fetched;
            return fetched;
        }

        private void LoadBuiltInCannedCategories()
        {
            _builtInCannedCategories.Clear();
            if (string.IsNullOrEmpty(_systemDbPath) || !File.Exists(_systemDbPath))
            {
                return;
            }
            string cacheKey = _systemDbPath + "|" + _lang;
            string raw;
            if (!s_builtInCannedCache.TryGetValue(cacheKey, out raw))
            {
                raw = PhraseNative.LookupRawData(_systemDbPath, "@CANNED:" + _lang, 32768);
                if (!string.IsNullOrEmpty(raw))
                {
                    s_builtInCannedCache[cacheKey] = raw;
                }
            }
            if (string.IsNullOrEmpty(raw))
            {
                return;
            }
            string prefix = T("[內建] ", "[内置] ", "[Built-in] ");
            string[] catRecords = raw.Split(new[] { '\x1E' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < catRecords.Length; ++i)
            {
                string[] fields = catRecords[i].Split('\x1F');
                if (fields.Length < 2 || string.IsNullOrEmpty(fields[0]))
                {
                    continue;
                }
                bool isBtn = fields[1] == "1";
                var items = new List<string>();
                for (int j = 2; j < fields.Length; ++j)
                {
                    if (!string.IsNullOrEmpty(fields[j]))
                    {
                        items.Add(fields[j]);
                    }
                }
                _builtInCannedCategories.Add(new CannedCategoryEntry(fields[0], isBtn, items)
                {
                    IsBuiltIn = true,
                    DisplayPrefix = prefix
                });
            }
        }

        private void EnsureBuiltInSnippetsLoaded()
        {
            if (!_builtInSnippetsLoaded)
            {
                _builtInSnippetsLoaded = true;
                LoadBuiltInCannedCategories();
            }
        }

        private void EnsureSnippetsPopulated()
        {
            if (!_builtInSnippetsLoaded || !_snippetsListPopulated)
            {
                PopulateSnippetsList(null);
            }
        }

        private void PopulateSnippetsList(string selectCategoryName = null)
        {
            EnsureBuiltInSnippetsLoaded();
            _snippetsListPopulated = true;
            _loadingSnippetPane = true;
            try
            {
                _lstSnippetCategories.Items.Clear();
                int selIdx = -1;
                for (int i = 0; i < _userCannedCategories.Count; ++i)
                {
                    CannedCategoryEntry c = _userCannedCategories[i];
                    int addedIdx = _lstSnippetCategories.Items.Add(c);
                    if (!string.IsNullOrEmpty(selectCategoryName) &&
                        string.Equals(c.Name, selectCategoryName, StringComparison.Ordinal))
                    {
                        selIdx = addedIdx;
                    }
                }
                for (int i = 0; i < _builtInCannedCategories.Count; ++i)
                {
                    CannedCategoryEntry b = _builtInCannedCategories[i];
                    int addedIdx = _lstSnippetCategories.Items.Add(b);
                    if (selIdx < 0 && !string.IsNullOrEmpty(selectCategoryName) &&
                        string.Equals(b.Name, selectCategoryName, StringComparison.Ordinal))
                    {
                        selIdx = addedIdx;
                    }
                }
                if (_lstSnippetCategories.Items.Count > 0)
                {
                    _lstSnippetCategories.SelectedIndex = selIdx >= 0 ? selIdx : 0;
                }
            }
            finally
            {
                _loadingSnippetPane = false;
            }
            RefreshSelectedSnippetCategory();
        }

        private void RefreshSelectedSnippetCategory()
        {
            _loadingSnippetPane = true;
            try
            {
                _lstSnippetItems.Items.Clear();
                var cat = _lstSnippetCategories.SelectedItem as CannedCategoryEntry;
                bool editable = (cat != null && !cat.IsBuiltIn);
                if (cat == null)
                {
                    _chkSnippetButtonGrid.Checked = false;
                    _chkSnippetButtonGrid.Enabled = false;
                }
                else
                {
                    _chkSnippetButtonGrid.Enabled = editable;
                    _chkSnippetButtonGrid.Checked = cat.IsButtonList;
                    for (int i = 0; i < cat.Items.Count; ++i)
                    {
                        _lstSnippetItems.Items.Add(cat.Items[i]);
                    }
                }
                if (_btnSnippetRemCat != null) _btnSnippetRemCat.Enabled = editable;
                if (_txtNewSnippetItem != null) _txtNewSnippetItem.Enabled = editable;
                if (_btnSnippetAddItem != null) _btnSnippetAddItem.Enabled = editable;
                if (_btnSnippetDelItem != null) _btnSnippetDelItem.Enabled = editable;
                if (_btnSnippetUpItem != null) _btnSnippetUpItem.Enabled = editable;
                if (_btnSnippetDnItem != null) _btnSnippetDnItem.Enabled = editable;
            }
            finally
            {
                _loadingSnippetPane = false;
            }
        }

        private void AddSnippetCategory()
        {
            EnsureSnippetsPopulated();
            string name = (_txtNewSnippetCategory.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(name))
                name = T("自訂罐頭訊息", "自定义罐头讯息", "Custom Snippets");
            for (int i = 0; i < _userCannedCategories.Count; ++i)
            {
                if (string.Equals(_userCannedCategories[i].Name, name, StringComparison.Ordinal))
                {
                    _lstSnippetCategories.SelectedIndex = i;
                    return;
                }
            }
            _userCannedCategories.Add(new CannedCategoryEntry(name, false));
            _userCannedDirty = true;
            MarkDirty();
            _txtNewSnippetCategory.Clear();
            PopulateSnippetsList(name);
        }

        private void RemoveSelectedSnippetCategory()
        {
            EnsureSnippetsPopulated();
            var cat = _lstSnippetCategories.SelectedItem as CannedCategoryEntry;
            if (cat == null || cat.IsBuiltIn) return;
            int idx = _userCannedCategories.IndexOf(cat);
            if (idx < 0) return;
            _userCannedCategories.RemoveAt(idx);
            _userCannedDirty = true;
            MarkDirty();
            PopulateSnippetsList(null);
        }

        private void AddSnippetItem()
        {
            EnsureSnippetsPopulated();
            string val = (_txtNewSnippetItem.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(val)) return;
            var cat = _lstSnippetCategories.SelectedItem as CannedCategoryEntry;
            if (cat != null && cat.IsBuiltIn) return;
            if (cat == null)
            {
                string defaultName = T("自訂罐頭訊息", "自定义罐头讯息", "Custom Snippets");
                cat = new CannedCategoryEntry(defaultName, false);
                _userCannedCategories.Add(cat);
                PopulateSnippetsList(defaultName);
            }
            cat.Items.Add(val);
            _userCannedDirty = true;
            MarkDirty();
            _txtNewSnippetItem.Clear();
            RefreshSelectedSnippetCategory();
            if (_lstSnippetItems.Items.Count > 0)
                _lstSnippetItems.SelectedIndex = _lstSnippetItems.Items.Count - 1;
        }

        private void RemoveSelectedSnippetItem()
        {
            EnsureSnippetsPopulated();
            var cat = _lstSnippetCategories.SelectedItem as CannedCategoryEntry;
            int idx = _lstSnippetItems.SelectedIndex;
            if (cat == null || cat.IsBuiltIn || idx < 0 || idx >= cat.Items.Count) return;
            cat.Items.RemoveAt(idx);
            _userCannedDirty = true;
            MarkDirty();
            RefreshSelectedSnippetCategory();
        }

        private void MoveSelectedSnippetItem(int delta)
        {
            EnsureSnippetsPopulated();
            var cat = _lstSnippetCategories.SelectedItem as CannedCategoryEntry;
            int idx = _lstSnippetItems.SelectedIndex;
            if (cat == null || cat.IsBuiltIn || idx < 0 || idx >= cat.Items.Count) return;
            int next = idx + delta;
            if (next < 0 || next >= cat.Items.Count) return;
            string tmp = cat.Items[idx];
            cat.Items[idx] = cat.Items[next];
            cat.Items[next] = tmp;
            _userCannedDirty = true;
            MarkDirty();
            RefreshSelectedSnippetCategory();
            _lstSnippetItems.SelectedIndex = next;
        }

        private void ShowEditPhraseDialog()
        {
            if (_phraseGrid == null || _phraseGrid.SelectedRows.Count == 0) return;
            var key = _phraseGrid.SelectedRows[0].Tag as PhraseRowKey;
            if (key == null || string.IsNullOrEmpty(key.Phrase)) return;
            using (Form dlg = CreateEditPhraseDialog(key))
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    RefreshPhraseGrid();
                    PlistStore.SignalConfigReload(_userDir);
                }
            }
        }

        private static List<string> SplitGlyphs(string text)
        {
            var glyphs = new List<string>();
            if (string.IsNullOrEmpty(text)) return glyphs;
            for (int i = 0; i < text.Length; ++i)
            {
                if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    glyphs.Add(text.Substring(i, 2));
                    ++i;
                }
                else
                {
                    glyphs.Add(text[i].ToString());
                }
            }
            return glyphs;
        }

        internal Form CreateEditPhraseDialog(PhraseRowKey existing)
        {
            string phrase = existing != null ? (existing.Phrase ?? string.Empty) : string.Empty;
            string rawReading = existing != null ? (existing.Reading ?? string.Empty) : string.Empty;
            bool isCantoAbbrev = rawReading.StartsWith("\u7CB5\u7C21:", StringComparison.Ordinal);
            bool isCantoToned = rawReading.StartsWith("\u7CB5\u8ABF:", StringComparison.Ordinal);
            bool isCanto = !isCantoAbbrev && !isCantoToned && rawReading.StartsWith("\u7CB5:", StringComparison.Ordinal);
            string activeScheme = GetActiveCantoneseScheme();
            string body = isCantoAbbrev || isCantoToned
                ? rawReading.Substring(3).Trim()
                : (isCanto ? rawReading.Substring(2) : rawReading);
            string[] existingParts = body.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (isCanto && existingParts.Length > 0)
            {
                string[] converted = PhraseNative.LookupReadingsForChar(
                    _systemDbPath ?? string.Empty,
                    "@CANTO_CONVERT:" + activeScheme + ":" + body);
                if (converted != null && converted.Length == existingParts.Length)
                {
                    existingParts = converted;
                }
            }
            List<string> glyphs = SplitGlyphs(phrase);

            var dlgFonts = new WinFormsDpiHelper.DpiFontBag();
            float dlgScale = _dpiScale;
            Icon dlgIcon = TryExtractAppIcon();
            var dlg = new SimulatedTestAwareForm(_testDpiScale.HasValue)
            {
                Text = T("編輯詞彙讀音", "编辑词汇读音", "Edit Phrase Reading"),
                AutoScaleMode = AutoScaleMode.None,
                Font = dlgFonts.Create("Microsoft JhengHei UI", 9.5f, dlgScale),
                BackColor = Color.FromArgb(248, 250, 252),
                FormBorderStyle = FormBorderStyle.Sizable,
                StartPosition = FormStartPosition.CenterParent,
                Size = WinFormsDpiHelper.ClampToWorkingArea(SSize(500, 360), dlgScale, _testDpiScale.HasValue),
                MinimumSize = WinFormsDpiHelper.ClampToWorkingArea(SSize(420, 280), dlgScale, _testDpiScale.HasValue)
            };
            if (dlgIcon != null)
            {
                dlg.Icon = dlgIcon;
            }
            dlg.DpiChanged += (s, e) =>
            {
                if (_testDpiScale.HasValue) return;
                WinFormsDpiHelper.HandleFormDpiChanged(dlg, e, ref dlgScale, dlgFonts, 420, 280, null);
            };
            dlg.Disposed += (s, e) =>
            {
                if (dlgIcon != null)
                {
                    dlgIcon.Dispose();
                    dlgIcon = null;
                }
                dlgFonts.Dispose();
            };

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = SPad(12) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            layout.Controls.Add(new Label
            {
                Text = T("為每個字選擇或輸入正確讀音（破音字可由下拉選單點選）：", "为每个字选择或输入正确读音（多音字可由下拉菜单点选）：", "Choose or type the reading for each character (select polyphones from the dropdown):"),
                AutoSize = true,
                UseMnemonic = false,
                Dock = DockStyle.Fill,
                Margin = SPad(0, 0, 0, 8)
            }, 0, 0);

            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BorderStyle = BorderStyle.FixedSingle, BackColor = Color.White, Padding = SPad(8) };
            var charGrid = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
            charGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            charGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            var combos = new List<ComboBox>();
            if (isCantoAbbrev || isCantoToned)
            {
                int row = charGrid.RowCount++;
                charGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                charGrid.Controls.Add(new Label
                {
                    Text = phrase,
                    Font = dlgFonts.Create("Microsoft JhengHei UI", 12.0f, dlgScale, FontStyle.Bold),
                    AutoSize = true,
                    UseMnemonic = false,
                    Anchor = AnchorStyles.Left,
                    Margin = SPad(4, 4, 14, 4)
                }, 0, row);

                var cmb = new ComboBox
                {
                    DropDownStyle = ComboBoxStyle.DropDown,
                    Width = S(220),
                    Margin = SPad(4, 4, 4, 4)
                };
                if (!string.IsNullOrEmpty(body))
                {
                    cmb.Items.Add(body);
                    cmb.Text = body;
                }
                combos.Add(cmb);
                charGrid.Controls.Add(cmb, 1, row);
            }
            else
            {
                for (int i = 0; i < glyphs.Count; ++i)
                {
                    string glyph = glyphs[i];
                    string curSyl = (i < existingParts.Length) ? existingParts[i] : string.Empty;
                    int row = charGrid.RowCount++;
                    charGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                    charGrid.Controls.Add(new Label
                    {
                        Text = glyph,
                        Font = dlgFonts.Create("Microsoft JhengHei UI", 12.0f, dlgScale, FontStyle.Bold),
                        AutoSize = true,
                        UseMnemonic = false,
                        Anchor = AnchorStyles.Left,
                        Margin = SPad(4, 4, 14, 4)
                    }, 0, row);

                    var cmb = new ComboBox
                    {
                        DropDownStyle = ComboBoxStyle.DropDown,
                        Width = S(220),
                        Margin = SPad(4, 4, 4, 4)
                    };
                    if (File.Exists(_systemDbPath))
                    {
                        string[] cands = isCanto
                            ? LookupCharReadingsCached("@CANTO_SCHEME:" + activeScheme + ":" + glyph)
                            : LookupCharReadingsCached(glyph);
                        if (isCanto && cands.Length == 0)
                        {
                            cands = LookupCharReadingsCached("@CANTO:" + glyph);
                        }
                        for (int j = 0; j < cands.Length; ++j)
                        {
                            string item = cands[j];
                            if (item.StartsWith("\u7CB5:", StringComparison.Ordinal)) item = item.Substring(2);
                            if (!string.IsNullOrEmpty(item) && !cmb.Items.Contains(item))
                            {
                                cmb.Items.Add(item);
                            }
                        }
                    }
                    if (!string.IsNullOrEmpty(curSyl) && !cmb.Items.Contains(curSyl))
                    {
                        cmb.Items.Insert(0, curSyl);
                    }
                    cmb.Text = curSyl;
                    combos.Add(cmb);
                    charGrid.Controls.Add(cmb, 1, row);
                }
            }
            scroll.Controls.Add(charGrid);
            layout.Controls.Add(scroll, 0, 1);

            var lblErr = new Label
            {
                AutoSize = true,
                UseMnemonic = false,
                ForeColor = Color.DarkRed,
                Visible = false,
                Dock = DockStyle.Fill,
                Margin = SPad(0, 6, 0, 0)
            };
            layout.Controls.Add(lblErr, 0, 2);

            var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, WrapContents = false, Padding = SPad(0, 8, 0, 0) };
            var btnCancel = new Button { Text = T("取消", "取消", "Cancel"), AutoSize = true, MinimumSize = SSize(88, 30), Padding = SPad(8, 2, 8, 2), Margin = SPad(6, 0, 0, 0), DialogResult = DialogResult.Cancel };
            var btnSave = new Button { Text = T("儲存", "保存", "Save"), AutoSize = true, MinimumSize = SSize(88, 30), Padding = SPad(8, 2, 8, 2), Margin = new Padding(0) };
            btnSave.Click += (s, e) =>
            {
                var updatedParts = new List<string>();
                for (int i = 0; i < combos.Count; ++i)
                {
                    string part = (combos[i].Text ?? string.Empty).Trim();
                    if (string.IsNullOrEmpty(part))
                    {
                        lblErr.Text = T("每個字皆需填寫讀音。", "每个字均需填写读音。", "Every character must have a reading.");
                        lblErr.Visible = true;
                        return;
                    }
                    updatedParts.Add(part);
                }
                string acceptedReading;
                int ok;
                if (isCantoAbbrev)
                {
                    acceptedReading = "\u7CB5\u7C21:" + updatedParts[0];
                    ok = PhraseNative.KeyKeyPhrase_AddOrUpdate(_userPhraseDbPath, phrase, acceptedReading);
                }
                else if (isCantoToned)
                {
                    acceptedReading = "\u7CB5\u8ABF:" + updatedParts[0];
                    ok = PhraseNative.KeyKeyPhrase_AddOrUpdate(_userPhraseDbPath, phrase, acceptedReading);
                }
                else if (isCanto)
                {
                    // Parse with the user's active Cantonese scheme FIRST so overlapping Yale syllables
                    // (e.g. Yale `jan` = 真 vs Jyutping `jan` = 人) never corrupt `@C:zan-...` to `@C:jan-...`.
                    string joined = string.Join(",", updatedParts.ToArray());
                    string schemeReading = activeScheme.ToLowerInvariant() + ":" + joined;
                    ok = PhraseNative.KeyKeyPhrase_AddOrUpdate(_userPhraseDbPath, phrase, schemeReading);
                    if (ok != 0)
                    {
                        acceptedReading = schemeReading;
                    }
                    else
                    {
                        acceptedReading = "\u7CB5:" + joined;
                        ok = PhraseNative.KeyKeyPhrase_AddOrUpdate(_userPhraseDbPath, phrase, acceptedReading);
                    }
                }
                else
                {
                    acceptedReading = string.Join(",", updatedParts.ToArray());
                    ok = PhraseNative.KeyKeyPhrase_AddOrUpdate(_userPhraseDbPath, phrase, acceptedReading);
                }

                if (ok != 0)
                {
                    if (!string.IsNullOrEmpty(rawReading))
                    {
                        PhraseNative.KeyKeyPhrase_DeletePhrase(_userPhraseDbPath, phrase, rawReading);
                        // Re-assert acceptedReading so scheme-equivalent keys (e.g. "粵:zan,hai" vs "yale:jan,hai")
                        // remain persisted under their canonical SQLite key without ever deleting the row.
                        PhraseNative.KeyKeyPhrase_AddOrUpdate(_userPhraseDbPath, phrase, acceptedReading);
                    }
                    dlg.DialogResult = DialogResult.OK;
                    if (dlg.Modal) dlg.Close();
                }
                else
                {
                    lblErr.Text = T("讀音格式無效或無法寫入詞庫。", "读音格式无效或无法写入词库。", "Invalid reading format or unable to save phrase.");
                    lblErr.Visible = true;
                }
            };
            bar.Controls.Add(btnCancel);
            bar.Controls.Add(btnSave);
            layout.Controls.Add(bar, 0, 3);
            dlg.Controls.Add(layout);
            dlg.AcceptButton = btnSave;
            dlg.CancelButton = btnCancel;
            return dlg;
        }

        private void ShowExcludedPhrasesDialog()
        {
            using (Form dlg = CreateExcludedPhrasesDialog())
            {
                dlg.ShowDialog(this);
            }
        }

        internal Form CreateExcludedPhrasesDialog()
        {
            WinFormsDpiHelper.DpiFontBag unusedFonts;
            return CreateExcludedPhrasesDialog(out unusedFonts);
        }

        internal Form CreateExcludedPhrasesDialog(out WinFormsDpiHelper.DpiFontBag outFonts)
        {
            var dlgFonts = new WinFormsDpiHelper.DpiFontBag();
            outFonts = dlgFonts;
            float dlgScale = _dpiScale;
            Icon dlgIcon = TryExtractAppIcon();
            var dlg = new SimulatedTestAwareForm(_testDpiScale.HasValue)
            {
                Text = T("已排斥詞彙管理", "已排斥词汇管理", "Excluded Phrases"),
                AutoScaleMode = AutoScaleMode.None,
                Font = dlgFonts.Create("Microsoft JhengHei UI", 9.5f, dlgScale),
                BackColor = Color.FromArgb(248, 250, 252),
                FormBorderStyle = FormBorderStyle.Sizable,
                StartPosition = FormStartPosition.CenterParent,
                Size = WinFormsDpiHelper.ClampToWorkingArea(SSize(540, 420), dlgScale, _testDpiScale.HasValue),
                MinimumSize = WinFormsDpiHelper.ClampToWorkingArea(SSize(460, 320), dlgScale, _testDpiScale.HasValue)
            };
            if (dlgIcon != null)
            {
                dlg.Icon = dlgIcon;
            }
            dlg.DpiChanged += (s, e) =>
            {
                if (_testDpiScale.HasValue) return;
                WinFormsDpiHelper.HandleFormDpiChanged(dlg, e, ref dlgScale, dlgFonts, 460, 320, null);
            };
            dlg.Disposed += (s, e) =>
            {
                if (dlgIcon != null)
                {
                    dlgIcon.Dispose();
                    dlgIcon = null;
                }
                dlgFonts.Dispose();
            };

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = SPad(12) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            layout.Controls.Add(new Label
            {
                Text = T(
                    "在候選字視窗按 Delete 或 Ctrl+Backspace 排斥的詞彙會列於此處，可隨時還原。",
                    "在候选字窗口按 Delete 或 Ctrl+Backspace 排斥的词汇会列于此处，可随时还原。",
                    "Candidates excluded via Delete or Ctrl+Backspace in the candidate panel appear below."),
                AutoSize = true,
                UseMnemonic = false,
                Dock = DockStyle.Fill,
                Margin = SPad(0, 0, 0, 8)
            }, 0, 0);

            var grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
                MultiSelect = false,
                BackgroundColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle,
                RowHeadersVisible = false,
                EnableHeadersVisualStyles = false,
                GridColor = Color.FromArgb(226, 232, 240),
                ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single,
                ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
                {
                    BackColor = Color.FromArgb(241, 245, 249),
                    ForeColor = Color.FromArgb(30, 41, 59),
                    Font = dlgFonts.Create("Microsoft JhengHei UI", 9.0f, dlgScale, FontStyle.Bold),
                    SelectionBackColor = Color.FromArgb(241, 245, 249),
                    SelectionForeColor = Color.FromArgb(30, 41, 59)
                },
                DefaultCellStyle = new DataGridViewCellStyle
                {
                    SelectionBackColor = Color.FromArgb(219, 234, 254),
                    SelectionForeColor = Color.FromArgb(15, 23, 42)
                }
            };
            grid.RowTemplate.Height = Math.Max(24, S(28));
            grid.Columns.Add("Phrase", T("已排斥詞彙", "已排斥词汇", "Excluded Phrase"));
            grid.Columns.Add("Reading", T("讀音（粵語／注音）", "读音（粤语／注音）", "Reading (Cantonese / Bopomofo)"));
            EnableDoubleBuffering(grid);
            layout.Controls.Add(grid, 0, 1);

            Action reloadExclusions = () =>
            {
                grid.Rows.Clear();
                int cnt = PhraseNative.KeyKeyPhrase_GetExclusionCount(_userPhraseDbPath);
                var pBuf = new StringBuilder(256);
                var rBuf = new StringBuilder(512);
                for (int i = 0; i < cnt; ++i)
                {
                    pBuf.Clear();
                    rBuf.Clear();
                    if (PhraseNative.KeyKeyPhrase_GetExclusionRow(_userPhraseDbPath, i, pBuf, pBuf.Capacity, rBuf, rBuf.Capacity) != 0)
                    {
                        string p = pBuf.ToString();
                        string r = rBuf.ToString();
                        int idx = grid.Rows.Add(p, FormatHumanReading(r));
                        grid.Rows[idx].Tag = new PhraseRowKey(p, r);
                    }
                }
            };
            reloadExclusions();

            var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, WrapContents = false, Padding = SPad(0, 8, 0, 0) };
            var btnClose = new Button { Text = T("關閉", "关闭", "Close"), AutoSize = true, MinimumSize = SSize(92, 30), Padding = SPad(8, 2, 8, 2), Margin = SPad(6, 0, 0, 0), DialogResult = DialogResult.OK };
            var btnRestoreAll = new Button { Text = T("全部還原", "全部还原", "Restore All"), AutoSize = true, MinimumSize = SSize(96, 30), Padding = SPad(8, 2, 8, 2), Margin = SPad(6, 0, 0, 0) };
            var btnRestore = new Button { Text = T("還原選取", "还原选中", "Restore Selected"), AutoSize = true, MinimumSize = SSize(112, 30), Padding = SPad(8, 2, 8, 2), Margin = new Padding(0) };

            btnRestore.Click += (s, e) =>
            {
                if (grid.SelectedRows.Count == 0) return;
                var key = grid.SelectedRows[0].Tag as PhraseRowKey;
                if (key != null && PhraseNative.KeyKeyPhrase_RemoveExclusion(_userPhraseDbPath, key.Phrase, key.Reading) != 0)
                {
                    reloadExclusions();
                    PlistStore.SignalConfigReload(_userDir);
                }
            };
            btnRestoreAll.Click += (s, e) =>
            {
                bool changed = false;
                for (int i = 0; i < grid.Rows.Count; ++i)
                {
                    var key = grid.Rows[i].Tag as PhraseRowKey;
                    if (key != null && PhraseNative.KeyKeyPhrase_RemoveExclusion(_userPhraseDbPath, key.Phrase, key.Reading) != 0)
                        changed = true;
                }
                if (changed)
                {
                    reloadExclusions();
                    PlistStore.SignalConfigReload(_userDir);
                }
            };

            bar.Controls.Add(btnClose);
            bar.Controls.Add(btnRestoreAll);
            bar.Controls.Add(btnRestore);
            layout.Controls.Add(bar, 0, 2);
            dlg.Controls.Add(layout);
            dlg.CancelButton = btnClose;
            return dlg;
        }

        private Panel BuildAboutTab()
        {
            var page = SuspendBox(new Panel { AutoScroll = true, Padding = SPad(12, 8, 12, 12) });
            var stack = SuspendBox(new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                ColumnCount = 1,
                RowCount = 6
            });
            stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var hero = SuspendBox(new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, RowCount = 1, Margin = SPad(0, 0, 0, 10) });
            hero.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            hero.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            hero.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _aboutEmblem = null;
            _picAboutEmblem = new PictureBox { Size = SSize(64, 64), SizeMode = PictureBoxSizeMode.Zoom, Margin = SPad(0, 0, 14, 0) };
            var heroText = SuspendBox(new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, RowCount = 3, Margin = new Padding(0) });
            heroText.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            heroText.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            heroText.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            heroText.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            heroText.Controls.Add(new Label
            {
                Text = "KeyKey  1.0.7",
                Font = F(13.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(88, 28, 135),
                AutoSize = true,
                UseMnemonic = false,
                Dock = DockStyle.Fill,
                Margin = SPad(0, 4, 0, 2)
            }, 0, 0);
            heroText.Controls.Add(new Label
            {
                Text = T(
                    "粵語優先、齊備全套繁體中文輸入法，承襲經典 KeyKey 的流暢體驗。",
                    "粤语优先、齐备全套繁体中文输入法，承袭经典 KeyKey 的流畅体验。",
                    "Cantonese-first Traditional Chinese IME suite, carrying forward classic KeyKey."),
                ForeColor = Color.FromArgb(71, 85, 105),
                AutoSize = true,
                UseMnemonic = false,
                Dock = DockStyle.Fill,
                Margin = SPad(0, 0, 0, 2)
            }, 0, 1);
            string authorPrefix = T(
                "KeyKeyWin 由 Keith Li 創作，歡迎於 ",
                "KeyKeyWin 由 Keith Li 创作，欢迎在 ",
                "KeyKeyWin created by Keith Li, follow me on ");
            string linkedInDisplay = "LinkedIn";
            string authorMid = T(" 或 ", " 或 ", " or ");
            string siteDisplay = "keithli.com";
            string authorSuffix = T(" 追蹤我", " 关注我", "");
            string fullAuthorText = authorPrefix + linkedInDisplay + authorMid + siteDisplay + authorSuffix;
            _lnkAuthorCredit = new LinkLabel
            {
                Text = fullAuthorText,
                LinkColor = Color.FromArgb(109, 40, 217),
                ActiveLinkColor = Color.FromArgb(88, 28, 135),
                VisitedLinkColor = Color.FromArgb(109, 40, 217),
                ForeColor = Color.FromArgb(51, 65, 85),
                AutoSize = true,
                UseMnemonic = false,
                Dock = DockStyle.Fill,
                Margin = SPad(0, 2, 0, 2)
            };
            _lnkAuthorCredit.Links.Clear();
            _lnkAuthorCredit.Links.Add(authorPrefix.Length, linkedInDisplay.Length, "https://www.linkedin.com/in/keithlihk/");
            _lnkAuthorCredit.Links.Add(authorPrefix.Length + linkedInDisplay.Length + authorMid.Length, siteDisplay.Length, "https://keithli.com/");
            _lnkAuthorCredit.LinkClicked += (s, e) =>
            {
                string url = e.Link != null ? (e.Link.LinkData as string) : null;
                if (!string.IsNullOrEmpty(url))
                {
                    try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
                    catch { }
                }
            };
            heroText.Controls.Add(_lnkAuthorCredit, 0, 2);
            hero.Controls.Add(_picAboutEmblem, 0, 0);
            hero.Controls.Add(heroText, 1, 0);
            stack.Controls.Add(hero, 0, 0);

            _grpUpdate = SuspendBox(new WinFormsDpiHelper.WidthAwareGroupBox
            {
                Text = T("版本更新", "版本更新", "Software Update"),
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = SPad(10, 6, 10, 8),
                Margin = SPad(0, 0, 0, 10)
            });
            var updLayout = SuspendBox(new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                ColumnCount = 1,
                RowCount = 3,
                Margin = new Padding(0),
                Padding = new Padding(0)
            });
            updLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            updLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            updLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            updLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            _lblUpdateStatus = new Label
            {
                AutoSize = true,
                UseMnemonic = false,
                Dock = DockStyle.Fill,
                ForeColor = Color.FromArgb(51, 65, 85),
                Margin = SPad(0, 0, 0, 6)
            };
            _prgUpdate = new ProgressBar
            {
                Dock = DockStyle.Top,
                Height = S(10),
                Style = ProgressBarStyle.Marquee,
                Visible = false,
                Margin = SPad(0, 0, 0, 6)
            };
            var updBtnRow = SuspendBox(new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                WrapContents = true,
                Margin = new Padding(0),
                Padding = new Padding(0)
            });
            _btnCheckUpdate = new Button
            {
                Text = T("檢查更新", "检查更新", "Check for Updates"),
                UseMnemonic = false,
                AutoSize = true,
                MinimumSize = SSize(112, 30),
                Padding = SPad(10, 2, 10, 2),
                Margin = SPad(0, 0, 8, 2)
            };
            _btnCheckUpdate.Click += (s, e) =>
            {
                if (_updateBusy)
                {
                    RequestUserCancelUpdate();
                }
                else
                {
                    TriggerUserUpdateCheck();
                }
            };
            _btnInstallUpdate = new Button
            {
                Text = T("下載並立即升級", "下载并立即升级", "Download and Upgrade Now"),
                UseMnemonic = false,
                AutoSize = true,
                MinimumSize = SSize(156, 30),
                Padding = SPad(10, 2, 10, 2),
                Margin = SPad(0, 0, 8, 2),
                Visible = false
            };
            _btnInstallUpdate.Click += (s, e) => { BeginDownloadAndUpgradeAsync(); };
            _btnReleaseNotes = new Button
            {
                Text = T("查看更新內容", "查看更新内容", "View Release Notes"),
                UseMnemonic = false,
                AutoSize = true,
                MinimumSize = SSize(124, 30),
                Padding = SPad(10, 2, 10, 2),
                Margin = SPad(0, 0, 0, 2),
                Visible = false
            };
            _btnReleaseNotes.Click += (s, e) => { OpenValidatedReleaseNotesUrl(); };

            updBtnRow.Controls.Add(_btnCheckUpdate);
            updBtnRow.Controls.Add(_btnInstallUpdate);
            updBtnRow.Controls.Add(_btnReleaseNotes);
            updLayout.Controls.Add(_lblUpdateStatus, 0, 0);
            updLayout.Controls.Add(_prgUpdate, 0, 1);
            updLayout.Controls.Add(updBtnRow, 0, 2);
            _grpUpdate.Controls.Add(updLayout);
            ApplyUpdateIdleUi();
            stack.Controls.Add(_grpUpdate, 0, 1);

            stack.Controls.Add(new Label
            {
                Text = T(
                    "內建智慧粵語（耶魯、粵拼、劉錫祥、教院）、鬆馳粵拼 (RelaxHK，Keith Li 個人修訂的粵拼 .cin，具備寬鬆廣東話懶音拼法容錯)、\n" +
                    "倉頡五代（香港）、速成五代（香港）、倉頡三代、速成三代、五筆畫與注音，並支援匯入自訂 .cin 表格、常用字置頂與繁簡轉換。\n\n" +
                    "開放原始碼詞庫致謝（MIT License，詳見 THIRD_PARTY_NOTICES.md）：\n" +
                    "• RelaxHK 鬆馳粵拼 (Keith Li, MIT)  • OpenVanilla (MIT)  • Rime Cantonese / CanCLID (CC-BY-4.0)  • YuetYam (CC0-1.0)\n" +
                    "• Jackchows Cangjie5 HK (MIT)  • McBopomofo (MIT)  • OpenFormosa / ChiaKey-Lexicon (CC0-1.0 / CC-BY-4.0)  • OpenCC (Apache-2.0)",
                    "内置智慧粤语（耶鲁、粤拼、刘锡祥、教院）、松驰粤拼 (RelaxHK，Keith Li 个人修订的粤拼 .cin，具备宽松广东话懒音拼法容错)、\n" +
                    "仓颉五代（香港）、速成五代（香港）、仓颉三代、速成三代、五笔画与注音，并支持导入自定义 .cin 码表、常用字置顶与繁简转换。\n\n" +
                    "开源词库致谢（MIT License，详见 THIRD_PARTY_NOTICES.md）：\n" +
                    "• RelaxHK 松驰粤拼 (Keith Li, MIT)  • OpenVanilla (MIT)  • Rime Cantonese / CanCLID (CC-BY-4.0)  • YuetYam (CC0-1.0)\n" +
                    "• Jackchows Cangjie5 HK (MIT)  • McBopomofo (MIT)  • OpenFormosa / ChiaKey-Lexicon (CC0-1.0 / CC-BY-4.0)  • OpenCC (Apache-2.0)",
                    "Includes Smart Cantonese (Yale, Jyutping, Sidney Lau, EduHK), RelaxHK Cantonese (Keith Li's personal Cantonese .cin\n" +
                    "with relaxed Cantonese lazy-sound spelling tolerance), Cangjie 5 (HK), Quick 5 (HK), Cangjie 3, Quick 3, 5-Stroke, and Phonetic.\n\n" +
                    "Open-Source Lexicon Attributions (MIT License, see THIRD_PARTY_NOTICES.md):\n" +
                    "• RelaxHK .cin (Keith Li, MIT)  • OpenVanilla (MIT)  • Rime Cantonese / CanCLID (CC-BY-4.0)  • YuetYam (CC0-1.0)\n" +
                    "• Jackchows Cangjie5 HK (MIT)  • McBopomofo (MIT)  • OpenFormosa / ChiaKey-Lexicon (CC0-1.0 / CC-BY-4.0)  • OpenCC (Apache-2.0)"),
                AutoSize = true,
                UseMnemonic = false,
                Dock = DockStyle.Fill,
                Margin = SPad(0, 0, 0, 10)
            }, 0, 2);

            var grpSandbox = SuspendBox(new WinFormsDpiHelper.WidthAwareGroupBox
            {
                Text = T("即時試打測試區（按 Win + Space 切換至 KeyKey）", "实时试打测试区（按 Win + Space 切换至 KeyKey）", "Live Typing Sandbox (Press Win + Space to switch to KeyKey)"),
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = SPad(10, 6, 10, 10),
                Margin = SPad(0, 0, 0, 10)
            });
            _txtLiveSandbox = new TextBox
            {
                Dock = DockStyle.Top,
                Multiline = true,
                AcceptsReturn = true,
                ScrollBars = ScrollBars.Vertical,
                Height = S(56),
                Font = F(11f),
                Text = string.Empty
            };
            grpSandbox.Controls.Add(_txtLiveSandbox);
            stack.Controls.Add(grpSandbox, 0, 3);

            var metaStack = SuspendBox(new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, RowCount = 3, Margin = SPad(0, 0, 0, 8) });
            metaStack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            metaStack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            metaStack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            metaStack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            metaStack.Controls.Add(new Label
            {
                Text = T("使用者設定目錄：", "用户设置目录：", "User Data Directory: ") + _userDir,
                ForeColor = Color.FromArgb(71, 85, 105),
                AutoSize = true,
                UseMnemonic = false,
                Dock = DockStyle.Fill,
                Margin = SPad(0, 0, 0, 2)
            }, 0, 0);
            metaStack.Controls.Add(new Label
            {
                Text = T("系統詞庫路徑：", "系统词库路径：", "System Lexicon: ") + _systemDbPath,
                ForeColor = Color.FromArgb(71, 85, 105),
                AutoSize = true,
                UseMnemonic = false,
                Dock = DockStyle.Fill,
                Margin = SPad(0, 0, 0, 4)
            }, 0, 1);
            var lnkRelease = new LinkLabel
            {
                Text = T("GitHub 專案首頁與最新版本 (github.com/keithligh/KeyKeyWin/releases)", "GitHub 项目主页与最新版本 (github.com/keithligh/KeyKeyWin/releases)", "GitHub Project & Latest Releases (github.com/keithligh/KeyKeyWin/releases)"),
                AutoSize = true,
                UseMnemonic = false,
                Dock = DockStyle.Fill,
                Margin = SPad(0, 2, 0, 4)
            };
            lnkRelease.LinkClicked += (s, e) =>
            {
                try { Process.Start(new ProcessStartInfo("https://github.com/keithligh/KeyKeyWin/releases") { UseShellExecute = true }); }
                catch { }
            };
            metaStack.Controls.Add(lnkRelease, 0, 2);
            stack.Controls.Add(metaStack, 0, 4);

            var actionRow = SuspendBox(new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false });
            var btnOpenDir = new Button { Text = T("開啟設定資料夾", "打开设置文件夹", "Open User Data Folder"), AutoSize = true, MinimumSize = SSize(140, 32), Padding = SPad(8, 2, 8, 2) };
            btnOpenDir.Click += (s, e) =>
            {
                try
                {
                    Directory.CreateDirectory(_userDir);
                    Process.Start(new ProcessStartInfo("explorer.exe", "\"" + _userDir + "\"") { UseShellExecute = true });
                }
                catch (Exception ex)
                {
                    MessageBox.Show(
                        this,
                        T("無法開啟設定資料夾：", "无法打开设置文件夹：", "Unable to open user data folder: ") + ex.Message,
                        Text,
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                }
            };
            var btnQuickCin = new Button { Text = T("匯入 .cin 表格...", "导入 .cin 码表...", "Import .cin Table..."), AutoSize = true, MinimumSize = SSize(140, 32), Padding = SPad(8, 2, 8, 2) };
            btnQuickCin.Click += (s, e) => { SelectPage(_tabGeneric); InstallCinDialog(); };
            actionRow.Controls.Add(btnOpenDir);
            actionRow.Controls.Add(btnQuickCin);
            stack.Controls.Add(actionRow, 0, 5);

            page.Controls.Add(stack);
            return page;
        }

        // Signals user-initiated cancellation without disposing or detaching _updateCts,
        // letting the active async task unwind cleanly and restore the right UI state
        // (Idle after a canceled check, UpdateAvailable after a canceled download) before
        // its own finally block disposes the CancellationTokenSource.
        private void RequestUserCancelUpdate()
        {
            CancellationTokenSource active = _updateCts;
            if (active == null)
            {
                _updateBusy = false;
                if (_pendingUpdate != null && _pendingUpdate.Status == UpdateCheckStatus.UpdateAvailable)
                {
                    ApplyUpdateAvailableUi(_pendingUpdate);
                }
                else
                {
                    ApplyUpdateIdleUi();
                }
                return;
            }
            if (_btnCheckUpdate != null && !_btnCheckUpdate.IsDisposed)
            {
                _btnCheckUpdate.Enabled = false;
            }
            try { active.Cancel(); } catch { }
        }

        // Detaches and cancels any active update operation during form teardown, locale rebuild,
        // or starting a fresh request. Never calls Dispose() here; the owning async method's
        // finally block disposes its own CancellationTokenSource once execution unwinds.
        private void AbortAndDetachUpdateOperation()
        {
            CancellationTokenSource active = _updateCts;
            _updateCts = null;
            _updateBusy = false;
            if (active != null)
            {
                try { active.Cancel(); } catch { }
            }
        }

        private void ApplyUpdateIdleUi()
        {
            if (_lblUpdateStatus == null || _lblUpdateStatus.IsDisposed) return;
            string curVer = UpdateChecker.GetCurrentVersion();
            _lblUpdateStatus.ForeColor = Color.FromArgb(51, 65, 85);
            _lblUpdateStatus.Text = T(
                "目前安裝版本：v" + curVer + "。輸入法引擎 100% 離線，僅在點按「檢查更新」時透過 HTTPS 連線至 GitHub Releases。",
                "当前安装版本：v" + curVer + "。输入法引擎 100% 离线，仅在点击“检查更新”时通过 HTTPS 连接至 GitHub Releases。",
                "Installed version: v" + curVer + ". The IME engine is 100% offline; GitHub Releases is contacted over HTTPS only when you click Check for Updates.");
            if (_prgUpdate != null) _prgUpdate.Visible = false;
            if (_btnCheckUpdate != null)
            {
                _btnCheckUpdate.Text = T("檢查更新", "检查更新", "Check for Updates");
                _btnCheckUpdate.Enabled = true;
            }
            if (_btnInstallUpdate != null)
            {
                _btnInstallUpdate.Visible = false;
                _btnInstallUpdate.Enabled = true;
            }
            if (_btnReleaseNotes != null) _btnReleaseNotes.Visible = false;
            _pendingUpdate = null;
        }

        private void ApplyUpdateAvailableUi(UpdateCheckResult info)
        {
            if (info == null || _lblUpdateStatus == null || _lblUpdateStatus.IsDisposed) return;
            _pendingUpdate = info;
            string curVer = string.IsNullOrEmpty(info.CurrentVersion) ? UpdateChecker.GetCurrentVersion() : info.CurrentVersion;
            string newVer = info.LatestVersion ?? "";
            _lblUpdateStatus.ForeColor = Color.FromArgb(88, 28, 135);
            _lblUpdateStatus.Text = T(
                "發現新版本 v" + newVer + "（目前已安裝 v" + curVer + "）。下載後會驗證 SHA-256 校驗值，升級將完整保留您的個人詞庫、粵語詞頻、自訂 .cin 碼表與偏好設定。安裝完成後請重新啟動 Windows，以確保 KeyKeyWin 正常運作。",
                "发现新版本 v" + newVer + "（当前已安装 v" + curVer + "）。下载后会验证 SHA-256 校验值，升级将完整保留您的个人词库、粤语词频、自定义 .cin 码表与偏好设置。安装完成后请重新启动 Windows，以确保 KeyKeyWin 正常运作。",
                "New version v" + newVer + " is available (installed: v" + curVer + "). The installer is verified against SHA-256 before launch and preserves all user phrases, Cantonese frequencies, custom .cin tables, and preferences. Please reboot Windows after installing so KeyKeyWin operates properly.");
            if (_prgUpdate != null) _prgUpdate.Visible = false;
            if (_btnCheckUpdate != null)
            {
                _btnCheckUpdate.Text = T("重新檢查", "重新检查", "Check Again");
                _btnCheckUpdate.Enabled = true;
            }
            if (_btnInstallUpdate != null)
            {
                _btnInstallUpdate.Text = T(
                    "下載並立即升級 (v" + newVer + ")",
                    "下载并立即升级 (v" + newVer + ")",
                    "Download and Upgrade (v" + newVer + ")");
                _btnInstallUpdate.Visible = true;
                _btnInstallUpdate.Enabled = true;
            }
            if (_btnReleaseNotes != null)
            {
                _btnReleaseNotes.Visible = !string.IsNullOrEmpty(info.ReleasePageUrl);
            }
        }

        private void OpenValidatedReleaseNotesUrl()
        {
            string url = (_pendingUpdate != null && !string.IsNullOrEmpty(_pendingUpdate.ReleasePageUrl))
                ? _pendingUpdate.ReleasePageUrl
                : UpdateChecker.ReleasesFallbackWebUrl;
            Uri parsed;
            if (!Uri.TryCreate(url, UriKind.Absolute, out parsed) || !UpdateChecker.IsTrustedGitHubHtmlReleaseUri(parsed))
            {
                url = UpdateChecker.ReleasesFallbackWebUrl;
            }
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch { }
        }

        private void TriggerUserUpdateCheck()
        {
            if (OnUpdateCheckTriggeredForTest != null)
            {
                OnUpdateCheckTriggeredForTest();
                return;
            }
            BeginCheckForUpdatesAsync();
        }

        private async void BeginCheckForUpdatesAsync()
        {
            if (IsDisposed || Disposing || _updateBusy) return;
            AbortAndDetachUpdateOperation();
            _updateBusy = true;
            _pendingUpdate = null;
            var cts = new CancellationTokenSource();
            _updateCts = cts;

            if (_lblUpdateStatus != null)
            {
                _lblUpdateStatus.ForeColor = Color.FromArgb(51, 65, 85);
                _lblUpdateStatus.Text = T(
                    "正在透過 HTTPS 檢查 GitHub 最新版本...",
                    "正在通过 HTTPS 检查 GitHub 最新版本...",
                    "Checking GitHub Releases over HTTPS...");
            }
            if (_prgUpdate != null)
            {
                _prgUpdate.Style = ProgressBarStyle.Marquee;
                _prgUpdate.Visible = true;
            }
            if (_btnCheckUpdate != null)
            {
                _btnCheckUpdate.Text = T("取消", "取消", "Cancel");
                _btnCheckUpdate.Enabled = true;
            }
            if (_btnInstallUpdate != null) _btnInstallUpdate.Visible = false;
            if (_btnReleaseNotes != null) _btnReleaseNotes.Visible = false;

            try
            {
                UpdateCheckResult res = await UpdateChecker.CheckLatestReleaseAsync(cts.Token);
                if (IsDisposed || Disposing || _updateCts != cts) return;

                _updateBusy = false;
                if (_prgUpdate != null) _prgUpdate.Visible = false;

                if (res.Status == UpdateCheckStatus.UpToDate)
                {
                    if (_lblUpdateStatus != null)
                    {
                        _lblUpdateStatus.ForeColor = Color.FromArgb(22, 101, 52);
                        _lblUpdateStatus.Text = T(
                            "您目前已是最新版本（v" + res.CurrentVersion + "）。",
                            "您当前已是最新版本（v" + res.CurrentVersion + "）。",
                            "KeyKeyWin is up to date (v" + res.CurrentVersion + ").");
                    }
                    if (_btnCheckUpdate != null)
                    {
                        _btnCheckUpdate.Text = T("檢查更新", "检查更新", "Check for Updates");
                        _btnCheckUpdate.Enabled = true;
                    }
                    if (_btnReleaseNotes != null)
                    {
                        _pendingUpdate = res;
                        _btnReleaseNotes.Visible = !string.IsNullOrEmpty(res.ReleasePageUrl);
                    }
                }
                else if (res.Status == UpdateCheckStatus.UpdateAvailable)
                {
                    ApplyUpdateAvailableUi(res);
                }
                else
                {
                    if (_lblUpdateStatus != null)
                    {
                        _lblUpdateStatus.ForeColor = Color.FromArgb(185, 28, 28);
                        _lblUpdateStatus.Text = T(
                            "檢查更新失敗：" + (res.ErrorMessage ?? "無法連線至 GitHub。"),
                            "检查更新失败：" + (res.ErrorMessage ?? "无法连接至 GitHub。"),
                            "Update check failed: " + (res.ErrorMessage ?? "Unable to reach GitHub Releases."));
                    }
                    if (_btnCheckUpdate != null)
                    {
                        _btnCheckUpdate.Text = T("重試檢查", "重试检查", "Retry");
                        _btnCheckUpdate.Enabled = true;
                    }
                    if (_btnReleaseNotes != null) _btnReleaseNotes.Visible = true;
                }
            }
            catch (OperationCanceledException)
            {
                if (!IsDisposed && !Disposing && _updateCts == cts)
                {
                    _updateBusy = false;
                    ApplyUpdateIdleUi();
                }
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing && _updateCts == cts)
                {
                    _updateBusy = false;
                    if (_prgUpdate != null) _prgUpdate.Visible = false;
                    if (_lblUpdateStatus != null)
                    {
                        _lblUpdateStatus.ForeColor = Color.FromArgb(185, 28, 28);
                        _lblUpdateStatus.Text = T(
                            "檢查更新發生錯誤：" + ex.Message,
                            "检查更新发生错误：" + ex.Message,
                            "Update check error: " + ex.Message);
                    }
                    if (_btnCheckUpdate != null)
                    {
                        _btnCheckUpdate.Text = T("重試檢查", "重试检查", "Retry");
                        _btnCheckUpdate.Enabled = true;
                    }
                    if (_btnReleaseNotes != null) _btnReleaseNotes.Visible = true;
                }
            }
            finally
            {
                if (_updateCts == cts)
                {
                    _updateCts = null;
                }
                try { cts.Dispose(); } catch { }
            }
        }

        private Func<UpdateCheckResult, IProgress<UpdateDownloadProgress>, CancellationToken, Task<VerifiedInstallerResult>> _updateDownloadOverrideForTest;

        private Task<VerifiedInstallerResult> DownloadUpdateInstallerForUiAsync(
            UpdateCheckResult targetUpdate,
            IProgress<UpdateDownloadProgress> progress,
            CancellationToken ct)
        {
            if (_updateDownloadOverrideForTest != null)
            {
                return _updateDownloadOverrideForTest(targetUpdate, progress, ct);
            }
            return UpdateChecker.DownloadAndVerifyInstallerAsync(targetUpdate, progress, ct);
        }

        private async void BeginDownloadAndUpgradeAsync()
        {
            await BeginDownloadAndUpgradeCoreAsync();
        }

        private async Task BeginDownloadAndUpgradeCoreAsync()
        {
            if (IsDisposed || Disposing || _updateBusy || _pendingUpdate == null || _pendingUpdate.Status != UpdateCheckStatus.UpdateAvailable)
            {
                return;
            }

            if (_isDirty)
            {
                DialogResult saveChoice = MessageBox.Show(
                    this,
                    T(
                        "您在偏好設定中有尚未儲存的變更。要在下載並升級前先儲存嗎？\n\n按「是」儲存變更並繼續升級，按「否」略過未儲存變更並繼續，或按「取消」返回。",
                        "您在偏好设置中有尚未保存的更改。要在下载并升级前先保存吗？\n\n按“是”保存更改并继续升级，按“否”忽略未保存更改并继续，或按“取消”返回。",
                        "You have unsaved changes in Preferences. Save them before downloading and upgrading?\n\nClick Yes to save and continue, No to discard unsaved edits and continue, or Cancel to stay."),
                    Text,
                    MessageBoxButtons.YesNoCancel,
                    MessageBoxIcon.Question);
                if (saveChoice == DialogResult.Cancel)
                {
                    return;
                }
                if (saveChoice == DialogResult.Yes)
                {
                    SaveSettings(false);
                }
            }

            UpdateCheckResult targetUpdate = _pendingUpdate;
            AbortAndDetachUpdateOperation();
            _updateBusy = true;
            var cts = new CancellationTokenSource();
            _updateCts = cts;

            if (_btnInstallUpdate != null) _btnInstallUpdate.Enabled = false;
            if (_btnCheckUpdate != null)
            {
                _btnCheckUpdate.Text = T("取消下載", "取消下载", "Cancel Download");
                _btnCheckUpdate.Enabled = true;
            }
            if (_prgUpdate != null)
            {
                _prgUpdate.Style = ProgressBarStyle.Continuous;
                _prgUpdate.Minimum = 0;
                _prgUpdate.Maximum = 100;
                _prgUpdate.Value = 0;
                _prgUpdate.Visible = true;
            }
            if (_lblUpdateStatus != null)
            {
                _lblUpdateStatus.ForeColor = Color.FromArgb(51, 65, 85);
                _lblUpdateStatus.Text = T(
                    "正在下載 SHA256SUMS.txt 並準備下載 KeyKeyWin-Setup-" + targetUpdate.LatestVersion + ".exe...",
                    "正在下载 SHA256SUMS.txt 并准备下载 KeyKeyWin-Setup-" + targetUpdate.LatestVersion + ".exe...",
                    "Downloading SHA256SUMS.txt and preparing KeyKeyWin-Setup-" + targetUpdate.LatestVersion + ".exe...");
            }

            var progress = new Progress<UpdateDownloadProgress>(p =>
            {
                if (IsDisposed || Disposing || _updateCts != cts || p == null) return;
                if (p.VerifyingHash)
                {
                    if (_prgUpdate != null) _prgUpdate.Style = ProgressBarStyle.Marquee;
                    if (_lblUpdateStatus != null)
                    {
                        _lblUpdateStatus.Text = T(
                            "正在驗證安裝程式 SHA-256 數位雜湊...",
                            "正在验证安装程序 SHA-256 校验值...",
                            "Verifying installer SHA-256 digest...");
                    }
                    return;
                }
                double recvMb = p.BytesReceived / (1024.0 * 1024.0);
                double totalMb = p.TotalBytes / (1024.0 * 1024.0);
                int pct = (p.TotalBytes > 0) ? (int)Math.Max(0, Math.Min(100, (p.BytesReceived * 100L) / p.TotalBytes)) : 0;
                if (_prgUpdate != null && _prgUpdate.Style == ProgressBarStyle.Continuous)
                {
                    _prgUpdate.Value = pct;
                }
                if (_lblUpdateStatus != null)
                {
                    _lblUpdateStatus.Text = (p.TotalBytes > 0)
                        ? T(
                            string.Format(CultureInfo.InvariantCulture, "正在下載 v{0}（{1:0.0} / {2:0.0} MiB，{3}%）...", targetUpdate.LatestVersion, recvMb, totalMb, pct),
                            string.Format(CultureInfo.InvariantCulture, "正在下载 v{0}（{1:0.0} / {2:0.0} MiB，{3}%）...", targetUpdate.LatestVersion, recvMb, totalMb, pct),
                            string.Format(CultureInfo.InvariantCulture, "Downloading v{0} ({1:0.0} / {2:0.0} MiB, {3}%)...", targetUpdate.LatestVersion, recvMb, totalMb, pct))
                        : T(
                            string.Format(CultureInfo.InvariantCulture, "正在下載 v{0}（{1:0.0} MiB）...", targetUpdate.LatestVersion, recvMb),
                            string.Format(CultureInfo.InvariantCulture, "正在下载 v{0}（{1:0.0} MiB）...", targetUpdate.LatestVersion, recvMb),
                            string.Format(CultureInfo.InvariantCulture, "Downloading v{0} ({1:0.0} MiB)...", targetUpdate.LatestVersion, recvMb));
                }
            });

            VerifiedInstallerResult verified;
            try
            {
                verified = await DownloadUpdateInstallerForUiAsync(targetUpdate, progress, cts.Token);
                if (IsDisposed || Disposing || _updateCts != cts) return;
            }
            catch (OperationCanceledException)
            {
                if (!IsDisposed && !Disposing && _updateCts == cts)
                {
                    _updateBusy = false;
                    ApplyUpdateAvailableUi(targetUpdate);
                }
                return;
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing && _updateCts == cts)
                {
                    _updateBusy = false;
                    if (_prgUpdate != null) _prgUpdate.Visible = false;
                    if (_btnInstallUpdate != null) _btnInstallUpdate.Enabled = true;
                    if (_btnCheckUpdate != null)
                    {
                        _btnCheckUpdate.Text = T("重新檢查", "重新检查", "Check Again");
                        _btnCheckUpdate.Enabled = true;
                    }
                    if (_lblUpdateStatus != null)
                    {
                        _lblUpdateStatus.ForeColor = Color.FromArgb(185, 28, 28);
                        _lblUpdateStatus.Text = T(
                            "下載或 SHA-256 驗證失敗（已自動刪除暫存檔）：" + ex.Message,
                            "下载或 SHA-256 验证失败（已自动删除临时文件）：" + ex.Message,
                            "Download or SHA-256 verification failed (temporary file deleted): " + ex.Message);
                    }
                }
                return;
            }
            finally
            {
                if (_updateCts == cts)
                {
                    _updateCts = null;
                }
                try { cts.Dispose(); } catch { }
            }

            _updateBusy = false;
            if (_prgUpdate != null) _prgUpdate.Visible = false;
            if (_lblUpdateStatus != null)
            {
                _lblUpdateStatus.ForeColor = Color.FromArgb(22, 101, 52);
                _lblUpdateStatus.Text = T(
                    "SHA-256 驗證通過，正在啟動升級安裝程式...",
                    "SHA-256 验证通过，正在启动升级安装程序...",
                    "SHA-256 verified. Launching upgrade installer...");
            }

            if (_isDirty)
            {
                DialogResult saveLate = MessageBox.Show(
                    this,
                    T("偏好設定有未儲存的變更，要在啟動升級前儲存嗎？", "偏好设置中有未保存的更改，要在启动升级前保存吗？", "Save unsaved Preferences edits before launching the upgrade installer?"),
                    Text,
                    MessageBoxButtons.YesNoCancel,
                    MessageBoxIcon.Question);
                if (IsDisposed || Disposing) return;
                if (saveLate == DialogResult.Cancel)
                {
                    ApplyUpdateAvailableUi(targetUpdate);
                    return;
                }
                if (saveLate == DialogResult.Yes)
                {
                    SaveSettings(false);
                }
            }

            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = verified.InstallerPath,
                    Arguments = "--upgrade",
                    WorkingDirectory = verified.StageDirectory,
                    UseShellExecute = true
                });
                Close();
            }
            catch (Exception launchEx)
            {
                if (!IsDisposed && !Disposing)
                {
                    if (_btnInstallUpdate != null) _btnInstallUpdate.Enabled = true;
                    if (_btnCheckUpdate != null)
                    {
                        _btnCheckUpdate.Text = T("重新檢查", "重新检查", "Check Again");
                        _btnCheckUpdate.Enabled = true;
                    }
                    if (_lblUpdateStatus != null)
                    {
                        _lblUpdateStatus.ForeColor = Color.FromArgb(185, 28, 28);
                        _lblUpdateStatus.Text = T(
                            "安裝程式已通過 SHA-256 驗證，但無法自動啟動：" + launchEx.Message,
                            "安装程序已通过 SHA-256 验证，但无法自动启动：" + launchEx.Message,
                            "Installer passed SHA-256 verification, but could not be launched: " + launchEx.Message);
                    }
                }
            }
        }

        private static void SelectComboByKey(ComboBox cmb, string key)
        {
            for (int i = 0; i < cmb.Items.Count; ++i)
            {
                if (cmb.Items[i] is KeyValuePair<string, string>)
                {
                    var kv = (KeyValuePair<string, string>)cmb.Items[i];
                    if (string.Equals(kv.Key, key, StringComparison.Ordinal))
                    {
                        cmb.SelectedIndex = i;
                        return;
                    }
                }
            }
            if (cmb.Items.Count > 0) cmb.SelectedIndex = 0;
        }

        private static string SelectedComboKey(ComboBox cmb, string fallback)
        {
            if (cmb.SelectedItem is KeyValuePair<string, string>)
            {
                return ((KeyValuePair<string, string>)cmb.SelectedItem).Key;
            }
            return fallback;
        }

        private List<ModuleListItem> BuildAllModuleItems()
        {
            var list = new List<ModuleListItem>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            Action<string, string> add = (id, name) =>
            {
                if (!string.IsNullOrEmpty(id) && seen.Add(id))
                {
                    list.Add(new ModuleListItem(id, name));
                }
            };

            add("SmartCantonese", T("智慧粵語（耶魯／粵拼）", "智慧粤语（耶鲁／粤拼）", "Smart Cantonese (Yale/Jyutping)"));
            add("Generic-Relaxhk-cin", T("鬆馳粵拼 (RelaxHK)", "松驰粤拼 (RelaxHK)", "RelaxHK Cantonese (鬆馳粵拼)"));
            add("Generic-simplex5-hk-cin", T("速成五代（香港）", "速成五代（香港）", "Quick 5 (HK)"));
            add("Generic-cj5-hk-cin", T("倉頡五代（香港）", "仓颉五代（香港）", "Cangjie 5 (HK)"));
            add("Generic-simplex-cin", T("速成三代", "速成三代", "Quick 3"));
            add("Generic-cj-cin", T("倉頡三代", "仓颉三代", "Cangjie 3"));
            add("Generic-stroke5-cin", T("五筆畫", "五笔画", "5-Stroke"));
            add("SmartMandarin", T("好打注音", "好打注音", "Smart Phonetic"));
            add("TraditionalMandarin", T("傳統注音", "传统注音", "Traditional Phonetic"));

            for (int i = 0; i < _installedGenericCins.Count; ++i)
            {
                CinTableInfo cin = _installedGenericCins[i];
                add(cin.ModuleId, cin.GetLocalizedName(_lang));
            }
            return list;
        }

        private void PopulateModuleManagementList()
        {
            _populatingModules = true;
            try
            {
                _chkModules.Items.Clear();
                _moduleListIds.Clear();

                List<string> suppressed = _generalDoc.GetArray("ModulesSuppressedFromUI");
                var suppressedSet = new HashSet<string>(suppressed, StringComparer.OrdinalIgnoreCase);
                List<ModuleListItem> items = BuildAllModuleItems();

                int checkedCount = 0;
                for (int i = 0; i < items.Count; ++i)
                {
                    ModuleListItem item = items[i];
                    bool isSuppressed = suppressedSet.Contains(item.Id) ||
                                        (item.Id == "TraditionalMandarin" && suppressedSet.Contains("TraditionalMandarins"));
                    bool isChecked = !isSuppressed;
                    if (isChecked) checkedCount++;
                    _moduleListIds.Add(item.Id);
                    _chkModules.Items.Add(item, isChecked);
                }

                // Guarantee at least one module stays checked (matches PanelGeneral.cs:372).
                if (checkedCount == 0 && _chkModules.Items.Count > 0)
                {
                    _chkModules.SetItemChecked(0, true);
                }
            }
            finally
            {
                _populatingModules = false;
            }

            SyncPrimaryImDropdownFromCheckedModules(-1, CheckState.Indeterminate);
        }

        private void OnModuleItemCheck(object sender, ItemCheckEventArgs e)
        {
            if (_populatingModules) return;

            if (e.NewValue == CheckState.Unchecked && _chkModules.CheckedItems.Count <= 1)
            {
                e.NewValue = CheckState.Checked;
                return;
            }

            SyncPrimaryImDropdownFromCheckedModules(e.Index, e.NewValue);
            MarkDirty();
        }

        private void SyncPrimaryImDropdownFromCheckedModules(int pendingIndex, CheckState pendingState)
        {
            string prevSelected = SelectedComboKey(_cmbPrimaryIm, _generalDoc.GetString("PrimaryInputMethod", PlistStore.DefaultPrimaryInputMethod));
            _cmbPrimaryIm.Items.Clear();

            string firstEnabledId = null;
            for (int i = 0; i < _chkModules.Items.Count; ++i)
            {
                bool isChecked = (i == pendingIndex)
                    ? (pendingState == CheckState.Checked)
                    : _chkModules.GetItemChecked(i);
                if (!isChecked) continue;

                var item = _chkModules.Items[i] as ModuleListItem;
                if (item == null) continue;
                if (firstEnabledId == null) firstEnabledId = item.Id;
                _cmbPrimaryIm.Items.Add(new KeyValuePair<string, string>(item.Id, item.DisplayName));
            }

            if (_cmbPrimaryIm.Items.Count == 0 && _chkModules.Items.Count > 0)
            {
                var fallbackItem = _chkModules.Items[0] as ModuleListItem;
                if (fallbackItem != null)
                {
                    firstEnabledId = fallbackItem.Id;
                    _cmbPrimaryIm.Items.Add(new KeyValuePair<string, string>(fallbackItem.Id, fallbackItem.DisplayName));
                }
            }

            bool foundPrev = false;
            for (int i = 0; i < _cmbPrimaryIm.Items.Count; ++i)
            {
                var kv = (KeyValuePair<string, string>)_cmbPrimaryIm.Items[i];
                if (string.Equals(kv.Key, prevSelected, StringComparison.Ordinal))
                {
                    _cmbPrimaryIm.SelectedIndex = i;
                    foundPrev = true;
                    break;
                }
            }
            if (!foundPrev && !string.IsNullOrEmpty(firstEnabledId))
            {
                SelectComboByKey(_cmbPrimaryIm, firstEnabledId);
            }
            if (_activeLayoutBatch == null)
            {
                WinFormsDpiHelper.FitComboBoxWidth(_cmbPrimaryIm, _dpiScale, 260, 440, Font);
            }
        }

        private void PopulateReverseLookupItems(string desiredSelection, Graphics measureGraphics = null)
        {
            _cmbReverseLookup.Items.Clear();
            _cmbReverseLookup.Items.Add(new KeyValuePair<string, string>("", T("停用字根反查", "停用字根反查", "Disabled")));
            _cmbReverseLookup.Items.Add(new KeyValuePair<string, string>("ReverseLookup-Cantonese-Yale", T("反查粵語耶魯拼音 (Yale)", "反查粤语耶鲁拼音 (Yale)", "Reverse Lookup: Cantonese Yale")));
            _cmbReverseLookup.Items.Add(new KeyValuePair<string, string>("ReverseLookup-Cantonese-Jyutping", T("反查粵語粵拼 (Jyutping)", "反查粤语粤拼 (Jyutping)", "Reverse Lookup: Cantonese Jyutping")));
            _cmbReverseLookup.Items.Add(new KeyValuePair<string, string>("ReverseLookup-Generic-Relaxhk-cin", T("反查鬆馳粵拼 (RelaxHK)", "反查松驰粤拼 (RelaxHK)", "Reverse Lookup: RelaxHK Cantonese")));
            _cmbReverseLookup.Items.Add(new KeyValuePair<string, string>("ReverseLookup-Generic-cj5-hk-cin", T("反查倉頡五代（香港）", "反查仓颉五代（香港）", "Reverse Lookup: Cangjie 5 (HK)")));
            _cmbReverseLookup.Items.Add(new KeyValuePair<string, string>("ReverseLookup-Generic-cj-cin", T("反查倉頡三代", "反查仓颉三代", "Reverse Lookup: Cangjie 3")));
            _cmbReverseLookup.Items.Add(new KeyValuePair<string, string>("ReverseLookup-Generic-stroke5-cin", T("反查五筆畫", "反查五笔画", "Reverse Lookup: 5-Stroke")));
            _cmbReverseLookup.Items.Add(new KeyValuePair<string, string>("ReverseLookup-Mandarin-bpmf-cin", T("反查注音讀音", "反查注音读音", "Reverse Lookup: Bopomofo")));
            _cmbReverseLookup.Items.Add(new KeyValuePair<string, string>("ReverseLookup-Mandarin-bpmf-cin-HanyuPinyin", T("反查漢語拼音", "反查汉语拼音", "Reverse Lookup: Hanyu Pinyin")));

            for (int i = 0; i < _installedGenericCins.Count; ++i)
            {
                CinTableInfo cin = _installedGenericCins[i];
                string revKey = "ReverseLookup-" + cin.ModuleId;
                string revLabel = T("反查：", "反查：", "Reverse Lookup: ") + cin.GetLocalizedName(_lang);
                _cmbReverseLookup.Items.Add(new KeyValuePair<string, string>(revKey, revLabel));
            }
            SelectComboByKey(_cmbReverseLookup, desiredSelection ?? string.Empty);
            WinFormsDpiHelper.FitComboBoxWidth(_cmbReverseLookup, _dpiScale, 260, 440, Font, measureGraphics);
        }

        private void PopulateGenericTabList(string selectModuleId)
        {
            _loadingGenericPane = true;
            try
            {
                _lstGenericModules.Items.Clear();
                List<CinTableInfo> allGeneric = GetAllConfigurableGenericModules();
                int targetIdx = -1;
                for (int i = 0; i < allGeneric.Count; ++i)
                {
                    CinTableInfo cin = allGeneric[i];
                    if (!_genericDocs.ContainsKey(cin.ModuleId))
                    {
                        _genericDocs[cin.ModuleId] = CinHelper.LoadOrCreateDefaultGenericPlist(_userDir, cin.ModuleId);
                    }
                    _lstGenericModules.Items.Add(new ModuleListItem(cin.ModuleId, cin.GetLocalizedName(_lang)));
                    if (!string.IsNullOrEmpty(selectModuleId) &&
                        string.Equals(cin.ModuleId, selectModuleId, StringComparison.OrdinalIgnoreCase))
                    {
                        targetIdx = i;
                    }
                }

                if (_lstGenericModules.Items.Count > 0)
                {
                    _lstGenericModules.SelectedIndex = targetIdx >= 0 ? targetIdx : 0;
                }
                else
                {
                    _activeGenericModuleId = null;
                }
            }
            finally
            {
                _loadingGenericPane = false;
            }
            LoadSelectedGenericPane();
        }

        private void OnGenericModuleSelectedIndexChanged(object sender, EventArgs e)
        {
            if (_loadingGenericPane) return;
            CommitActiveGenericControlsToDoc();
            LoadSelectedGenericPane();
        }

        private void OnGenericOptionChanged(object sender, EventArgs e)
        {
            if (_loadingGenericPane) return;
            CommitActiveGenericControlsToDoc();
        }

        private void CommitActiveGenericControlsToDoc()
        {
            if (string.IsNullOrEmpty(_activeGenericModuleId)) return;
            PlistDocument doc;
            if (!_genericDocs.TryGetValue(_activeGenericModuleId, out doc) || doc == null) return;

            doc.SetString("MaximumRadicalLength", ((int)_numGenMaxLen.Value).ToString());
            doc.SetBool("ShouldCommitAtMaximumRadicalLength", _chkGenCommitAtMax.Checked);
            doc.SetBool("UseDynamicFrequency", _chkGenDynamicFreq.Checked);
            doc.SetBool("ClearReadingBufferAtCompositionError", _chkGenClearOnError.Checked);
            doc.SetBool("ComposeWhileTyping", _chkGenAutoCompose.Checked);
            doc.SetBool("UseSpaceAsFirstCandidateSelectionKey", _chkGenSpaceFirst.Checked);
            doc.SetString("MatchOneChar", _txtGenMatchOne.Text ?? string.Empty);
            doc.SetString("MatchZeroOrMoreChar", _txtGenMatchMore.Text ?? string.Empty);
            if (string.Equals(_activeGenericModuleId, "Generic-cj5-hk-cin", StringComparison.Ordinal) ||
                string.Equals(_activeGenericModuleId, "Generic-simplex5-hk-cin", StringComparison.Ordinal) ||
                string.Equals(_activeGenericModuleId, "Generic-cj-cin", StringComparison.Ordinal) ||
                string.Equals(_activeGenericModuleId, "Generic-simplex-cin", StringComparison.Ordinal))
            {
                LoadCangjieSimplexControlsFromDocs();
            }
        }

        private void LoadSelectedGenericPane()
        {
            _loadingGenericPane = true;
            try
            {
                ModuleListItem selected = _lstGenericModules.SelectedItem as ModuleListItem;
                if (selected == null)
                {
                    _activeGenericModuleId = null;
                    _btnGenericRemove.Enabled = false;
                    _grpGenBasic.Enabled = false;
                    _grpGenTyping.Enabled = false;
                    _grpGenWildcard.Enabled = false;
                    _lblGenericTitle.Text = T("尚未安裝自訂 .cin 表格", "尚未安装自定义 .cin 码表", "No custom .cin tables installed");
                    _lblGenericSubtitle.Text = T(
                        "點擊左側「匯入 .cin...」、拖曳 .cin 檔案到此視窗，或在檔案總管雙擊 .cin 檔案即可安裝。",
                        "点击左侧“导入 .cin...”、拖曳 .cin 文件到此窗口，或在资源管理器双击 .cin 文件即可安装。",
                        "Click \"Import .cin...\", drag & drop a .cin file here, or double-click any .cin file in Windows Explorer.");
                    _numGenMaxLen.Value = 20;
                    _chkGenCommitAtMax.Checked = false;
                    _chkGenDynamicFreq.Checked = true;
                    _chkGenClearOnError.Checked = false;
                    _chkGenAutoCompose.Checked = false;
                    _chkGenSpaceFirst.Checked = false;
                    _txtGenMatchOne.Text = string.Empty;
                    _txtGenMatchMore.Text = string.Empty;
                    return;
                }

                _activeGenericModuleId = selected.Id;
                _grpGenBasic.Enabled = true;
                _grpGenTyping.Enabled = true;
                _grpGenWildcard.Enabled = true;

                CinTableInfo info = null;
                List<CinTableInfo> allGeneric = GetAllConfigurableGenericModules();
                for (int i = 0; i < allGeneric.Count; ++i)
                {
                    if (string.Equals(allGeneric[i].ModuleId, selected.Id, StringComparison.Ordinal))
                    {
                        info = allGeneric[i];
                        break;
                    }
                }
                bool isBuiltIn = (info != null && info.IsBuiltIn) || CinHelper.IsBuiltInGenericModule(selected.Id);
                bool hasUserFile = CinHelper.HasUserInstalledCinFile(_userDir, selected.Id);
                _btnGenericRemove.Enabled = hasUserFile;
                _lblGenericTitle.Text = selected.DisplayName;
                if (isBuiltIn && hasUserFile)
                {
                    _lblGenericSubtitle.Text = T(
                        "使用者自訂覆寫表格（點擊「移除」可還原為內建表格）",
                        "用户自定义覆盖码表（点击“移除”可还原为内置码表）",
                        "User .cin override active (click Remove to restore built-in table)");
                }
                else if (isBuiltIn)
                {
                    if (string.Equals(selected.Id, "Generic-Relaxhk-cin", StringComparison.OrdinalIgnoreCase))
                    {
                        _lblGenericSubtitle.Text = T(
                            "Keith Li 個人修訂粵拼 .cin 碼表，提供寬鬆拼法容錯，接受多種常見廣東話懶音變體。",
                            "Keith Li 个人修订粤拼 .cin 码表，提供宽松拼法容错，接受多种常见广东话懒音变体。",
                            "Keith Li's personal Cantonese .cin table with relaxed spelling tolerance accepting common lazy-sound (懶音) variants.");
                    }
                    else
                    {
                        _lblGenericSubtitle.Text = T(
                            "內建輸入法表格（可在「一般」分頁勾選啟用或停用）",
                            "内置输入法码表（可在“常规”分页勾选启用或停用）",
                            "Built-in Input Method Table (enable or disable in General tab)");
                    }
                }
                else
                {
                    _lblGenericSubtitle.Text = info != null
                        ? info.FileName + " (" + info.EntryCount + T(" 筆字根定義", " 条码表定义", " entries") + ")"
                        : selected.Id;
                }

                PlistDocument doc;
                if (!_genericDocs.TryGetValue(selected.Id, out doc) || doc == null)
                {
                    doc = CinHelper.LoadOrCreateDefaultGenericPlist(_userDir, selected.Id, info);
                    _genericDocs[selected.Id] = doc;
                }

                int maxLen = doc.GetInt("MaximumRadicalLength", (info != null && info.MaxKeystroke.HasValue) ? info.MaxKeystroke.Value : 20);
                bool defaultAuto = (!isBuiltIn)
                    ? ((info != null && info.AutoCompose.HasValue) ? info.AutoCompose.Value : true)
                    : (string.Equals(selected.Id, "Generic-Relaxhk-cin", StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(selected.Id, "Generic-stroke5-cin", StringComparison.OrdinalIgnoreCase));
                bool autoComp = doc.GetBool("ComposeWhileTyping", defaultAuto);
                bool clearErr = doc.GetBool("ClearReadingBufferAtCompositionError", false);
                if (autoComp && clearErr)
                {
                    clearErr = false;
                    doc.SetBool("ClearReadingBufferAtCompositionError", false);
                }
                _numGenMaxLen.Value = Math.Max(_numGenMaxLen.Minimum, Math.Min(_numGenMaxLen.Maximum, maxLen));
                _chkGenCommitAtMax.Checked = doc.GetBool("ShouldCommitAtMaximumRadicalLength", false);
                _chkGenDynamicFreq.Checked = doc.GetBool("UseDynamicFrequency", true);
                _chkGenClearOnError.Checked = clearErr;
                _chkGenAutoCompose.Checked = autoComp;
                _chkGenSpaceFirst.Checked = doc.GetBool("UseSpaceAsFirstCandidateSelectionKey", false);
                _txtGenMatchOne.Text = doc.GetString("MatchOneChar", string.Empty);
                _txtGenMatchMore.Text = doc.GetString("MatchZeroOrMoreChar", string.Empty);
            }
            finally
            {
                _loadingGenericPane = false;
            }
        }

        private static void ApplyMirroredGenericBool(PlistDocument doc, string key, bool value)
        {
            if (doc == null) return;
            doc.SetBool(key, value);
            if (value)
            {
                if (string.Equals(key, "ClearReadingBufferAtCompositionError", StringComparison.Ordinal))
                {
                    doc.SetBool("ComposeWhileTyping", false);
                }
                else if (string.Equals(key, "ComposeWhileTyping", StringComparison.Ordinal))
                {
                    doc.SetBool("ClearReadingBufferAtCompositionError", false);
                }
            }
        }

        private void RebindCangjieSimplexGeneration(string gen)
        {
            bool isGen3 = string.Equals(gen, "3", StringComparison.Ordinal);
            _activeCjModuleId = isGen3 ? "Generic-cj-cin" : "Generic-cj5-hk-cin";
            _activeSimplexModuleId = isGen3 ? "Generic-simplex-cin" : "Generic-simplex5-hk-cin";
            PlistDocument cj;
            if (_genericDocs.TryGetValue(_activeCjModuleId, out cj) && cj != null)
            {
                _cjDoc = cj;
            }
            PlistDocument sim;
            if (_genericDocs.TryGetValue(_activeSimplexModuleId, out sim) && sim != null)
            {
                _simplexDoc = sim;
            }
            if (_grpCj != null)
            {
                _grpCj.Text = isGen3
                    ? T("倉頡三代（經典 KeyKey）", "仓颉三代（经典 KeyKey）", "Cangjie 3 (Classic KeyKey)")
                    : T("倉頡五代（香港）", "仓颉五代（香港）", "Cangjie 5 (HK)");
            }
            if (_grpSimplex != null)
            {
                _grpSimplex.Text = isGen3
                    ? T("速成三代（經典 KeyKey）", "速成三代（经典 KeyKey）", "Quick 3 (Classic KeyKey)")
                    : T("速成五代（香港）", "速成五代（香港）", "Quick 5 (HK)");
            }
            LoadCangjieSimplexControlsFromDocs();
        }

        private void MirrorCangjieBoolOption(string key, bool value)
        {
            ApplyMirroredGenericBool(_cjDoc, key, value);
            if (string.Equals(_activeGenericModuleId, _activeCjModuleId, StringComparison.Ordinal))
            {
                LoadSelectedGenericPane();
            }
        }

        private void MirrorCangjieStringOption(string key, string value)
        {
            if (_cjDoc != null) _cjDoc.SetString(key, value);
            if (string.Equals(_activeGenericModuleId, _activeCjModuleId, StringComparison.Ordinal))
            {
                LoadSelectedGenericPane();
            }
        }

        private void MirrorSimplexBoolOption(string key, bool value)
        {
            ApplyMirroredGenericBool(_simplexDoc, key, value);
            if (string.Equals(_activeGenericModuleId, _activeSimplexModuleId, StringComparison.Ordinal))
            {
                LoadSelectedGenericPane();
            }
        }

        private void MirrorSimplexStringOption(string key, string value)
        {
            if (_simplexDoc != null) _simplexDoc.SetString(key, value);
            if (string.Equals(_activeGenericModuleId, _activeSimplexModuleId, StringComparison.Ordinal))
            {
                LoadSelectedGenericPane();
            }
        }

        private void LoadCangjieSimplexControlsFromDocs()
        {
            _loadingCjSimplex = true;
            try
            {
                if (_cjDoc != null)
                {
                    bool cjAuto = _cjDoc.GetBool("ComposeWhileTyping", false);
                    bool cjClear = _cjDoc.GetBool("ClearReadingBufferAtCompositionError", true);
                    if (cjAuto && cjClear)
                    {
                        cjClear = false;
                        _cjDoc.SetBool("ClearReadingBufferAtCompositionError", false);
                    }
                    _chkCjCommitAtMax.Checked = _cjDoc.GetBool("ShouldCommitAtMaximumRadicalLength", false);
                    _chkCjDynamicFreq.Checked = _cjDoc.GetBool("UseDynamicFrequency", false);
                    _chkCjAutoCompose.Checked = cjAuto;
                    _chkCjClearOnError.Checked = cjClear;
                    string cjMatchZero = _cjDoc.GetString("MatchZeroOrMoreChar", "*");
                    string cjMatchOne = _cjDoc.GetString("MatchOneChar", "?");
                    _chkCjWildcard.Checked = !string.IsNullOrEmpty(cjMatchZero) || !string.IsNullOrEmpty(cjMatchOne);
                    SelectComboByKey(_cmbCjPunctStyle, _cjDoc.GetString("UseOverrideTable", string.Empty));
                    string cjEnc = _cjDoc.GetString("UseCharactersSupportedByEncoding", string.Empty);
                    _chkCjAllowNonBig5.Checked = !string.Equals(cjEnc, "BIG-5", StringComparison.OrdinalIgnoreCase);
                }
                if (_simplexDoc != null)
                {
                    bool simAuto = _simplexDoc.GetBool("ComposeWhileTyping", false);
                    bool simClear = _simplexDoc.GetBool("ClearReadingBufferAtCompositionError", true);
                    if (simAuto && simClear)
                    {
                        simClear = false;
                        _simplexDoc.SetBool("ClearReadingBufferAtCompositionError", false);
                    }
                    bool defSimDyn = !string.Equals(_activeSimplexModuleId, "Generic-simplex-cin", StringComparison.Ordinal);
                    _chkSimplexDynamicFreq.Checked = _simplexDoc.GetBool("UseDynamicFrequency", defSimDyn);
                    _chkSimplexSpaceFirst.Checked = _simplexDoc.GetBool("UseSpaceAsFirstCandidateSelectionKey", false);
                    _chkSimplexAutoCompose.Checked = simAuto;
                    _chkSimplexClearOnError.Checked = simClear;
                    string simEnc = _simplexDoc.GetString("UseCharactersSupportedByEncoding", string.Empty);
                    _chkSimplexAllowNonBig5.Checked = !string.Equals(simEnc, "BIG-5", StringComparison.OrdinalIgnoreCase);
                }
            }
            finally
            {
                _loadingCjSimplex = false;
            }
        }

        private void PopulateControls()
        {
            List<Control> localBatch = null;
            if (_activeLayoutBatch == null)
            {
                localBatch = new List<Control>();
                WinFormsDpiHelper.SuspendContainerTree(this, localBatch);
            }
            _suppressDirty = true;
            try
            {
            using (Graphics measureG = Graphics.FromHwnd(IntPtr.Zero))
            {
            PopulateModuleManagementList();
            SelectComboByKey(_cmbPrimaryIm, _generalDoc.GetString("PrimaryInputMethod", PlistStore.DefaultPrimaryInputMethod));
            SelectComboByKey(_cmbInitialMode, _generalDoc.GetString("InitialInputMode", "Chinese"));
            _chkShiftToggle.Checked = !_generalDoc.GetBool("IgnoreShiftAsAlphanumericModeToggleKey", false);
            _chkCapsLockAlpha.Checked = _generalDoc.GetBool("EnablesCapsLockAsAlphanumericModeToggle", false);
            if (_chkCapsLockAlpha.Checked && _chkShiftToggle.Checked)
            {
                _chkShiftToggle.Checked = false;
            }
            _chkCtrlBackslash.Checked = _generalDoc.GetBool("ToggleInputMethodWithControlBackslash", true);

            var outFilters = _generalDoc.GetArray("ActivatedOutputFilters");
            _chkSimplified.Checked = outFilters.Contains("ChineseCharacterConvertor-TC2SC");
            SelectComboByKey(_cmbOneKeyTrigger, _generalDoc.GetString("OneKeyTriggerKey", ""));
            string simpKeyRaw = _generalDoc.Strings.ContainsKey("ChineseConverterToggleKey")
                ? _generalDoc.GetString("ChineseConverterToggleKey", "").Trim().ToLowerInvariant()
                : "s";
            if (string.Equals(simpKeyRaw, "none", StringComparison.OrdinalIgnoreCase)) simpKeyRaw = string.Empty;
            SelectComboByKey(_cmbSimpToggleKey, simpKeyRaw);
            SelectComboByKey(_cmbRepeatCommitKey, _generalDoc.GetString("RepeatLastCommitTextKey", "g").ToLowerInvariant());

            var aroundFilters = _generalDoc.GetArray("ActivatedAroundFilters");
            string activeRev = "";
            foreach (string af in aroundFilters)
            {
                if (af.StartsWith("ReverseLookup-", StringComparison.Ordinal))
                {
                    activeRev = af;
                    break;
                }
            }
            PopulateReverseLookupItems(activeRev, measureG);
            SelectComboByKey(_cmbUiLang, NormalizeUiLanguage(_generalDoc.GetString("UiLanguage", "zh-HK")));
            _chkAssociatedPhrase.Checked = aroundFilters.Contains("AssociatedPhrase");
            _chkBopomofoCorrection.Checked = aroundFilters.Contains("BopomofoCorrection");
            _chkShowNotify.Checked = _generalDoc.GetBool("ShouldUseNotifyWindow", false);
            if (_cmbPhraseReadingMode != null)
            {
                string primaryForPhrases = _generalDoc.GetString("PrimaryInputMethod", PlistStore.DefaultPrimaryInputMethod);
                bool preferBpmf = string.Equals(primaryForPhrases, "SmartMandarin", StringComparison.Ordinal) ||
                                  string.Equals(primaryForPhrases, "TraditionalMandarin", StringComparison.Ordinal);
                SelectComboByKey(_cmbPhraseReadingMode, preferBpmf ? "Bopomofo" : "Cantonese");
            }

            // Cantonese
            SelectComboByKey(_cmbCantoScheme, _cantoneseDoc.GetString("RomanizationScheme", "Yale"));
            _chkCantoFuzzy.Checked = _cantoneseDoc.GetBool("FuzzyLazySounds", false);
            _chkCantoAbbrev.Checked = _cantoneseDoc.GetBool("EnableInitialAbbreviations", false);
            string cantoSelKeys = _cantoneseDoc.GetString("CandidateSelectionKeys", "1234567890");
            if (!string.IsNullOrEmpty(cantoSelKeys) && _cmbCantoSelKeys.Items.IndexOf(cantoSelKeys) < 0)
            {
                _cmbCantoSelKeys.Items.Add(cantoSelKeys);
            }
            int cskIdx = _cmbCantoSelKeys.Items.IndexOf(cantoSelKeys);
            _cmbCantoSelKeys.SelectedIndex = cskIdx >= 0 ? cskIdx : 0;
            bool cantoSpaceSends = _cantoneseDoc.GetBool("UseSpaceAsFirstCandidateSelectionKey", false);
            SelectComboByKey(_cmbCantoSpaceMode, cantoSpaceSends ? "SendCandidate" : "NextPage");
            int cantoBufSize = _cantoneseDoc.GetInt("ComposingTextBufferSize", 15);
            _numCantoBufferSize.Value = Math.Max(_numCantoBufferSize.Minimum, Math.Min(_numCantoBufferSize.Maximum, cantoBufSize));
            _chkCantoDynamicFreq.Checked = _cantoneseDoc.GetBool("UseDynamicFrequency", true);
            _chkCantoNumericTones.Checked = _cantoneseDoc.GetBool("AllowNumericToneInput", false);
            _chkCantoEscClears.Checked = _cantoneseDoc.GetBool("ClearComposingTextWithEsc", true);
            _chkCantoShiftUppercase.Checked = _cantoneseDoc.GetBool("ShiftKeyAlwaysCommitUppercaseCharacters", true);
            _chkCantoMoveCursor.Checked = _cantoneseDoc.GetBool("MoveCursorAfterSelection", false);

            // Phonetic
            SelectComboByKey(_cmbBpmfLayout, _smartDoc.GetString("KeyboardLayout", "Standard"));
            SelectComboByKey(_cmbTradBpmfLayout, _tradDoc.GetString("KeyboardLayout", "Standard"));
            string selKeys = _smartDoc.GetString("CandidateSelectionKeys", "123456789");
            if (!string.IsNullOrEmpty(selKeys) && _cmbSelKeys.Items.IndexOf(selKeys) < 0)
            {
                _cmbSelKeys.Items.Add(selKeys);
            }
            int skIdx = _cmbSelKeys.Items.IndexOf(selKeys);
            _cmbSelKeys.SelectedIndex = skIdx >= 0 ? skIdx : 0;
            int bufSize = _smartDoc.GetInt("ComposingTextBufferSize", 15);
            _numBufferSize.Value = Math.Max(_numBufferSize.Minimum, Math.Min(_numBufferSize.Maximum, bufSize));
            _chkSpaceShowsCand.Checked = _smartDoc.GetBool("ShowCandidateListWithSpace", false);
            _chkEscClears.Checked = _smartDoc.GetBool("ClearComposingTextWithEsc", true);
            _chkShiftUppercase.Checked = _smartDoc.GetBool("ShiftKeyAlwaysCommitUppercaseCharacters", false);
            _chkMoveCursor.Checked = _smartDoc.GetBool("MoveCursorAfterSelection", false);
            string tradEnc = _tradDoc.GetString("UseCharactersSupportedByEncoding", string.Empty);
            _chkTradAllowNonBig5.Checked = !string.Equals(tradEnc, "BIG-5", StringComparison.OrdinalIgnoreCase);

            // Cangjie & Quick (independent Gen 5 HK vs Classic Gen 3 selector)
            string primaryImForGen = _generalDoc.GetString("PrimaryInputMethod", PlistStore.DefaultPrimaryInputMethod);
            string initCjGen = (string.Equals(primaryImForGen, "Generic-cj-cin", StringComparison.Ordinal) ||
                                string.Equals(primaryImForGen, "Generic-simplex-cin", StringComparison.Ordinal))
                ? "3"
                : "5";
            SelectComboByKey(_cmbCjGeneration, initCjGen);
            RebindCangjieSimplexGeneration(initCjGen);

            // Generic tab
            PopulateGenericTabList(_activeGenericModuleId);

            // Appearance
            SelectComboByKey(_cmbCandOrientation, _generalDoc.GetString("OneDimensionalCandidatePanelStyle", "vertical"));
            SelectComboByKey(_cmbTheme, _generalDoc.GetString("Win11ThemeMode", "Auto"));
            int fontSz = _generalDoc.GetInt("CandidateListFontSize", 14);
            _numFontSize.Value = Math.Max(_numFontSize.Minimum, Math.Min(_numFontSize.Maximum, fontSz));
            SelectComboByKey(_cmbHighlightColor, _generalDoc.GetString("HighlightColor", ""));
            SelectComboByKey(_cmbCandBgColor, _generalDoc.GetString("CandidateWindowBackgroundColor", ""));
            SelectComboByKey(_cmbCandTextColor, _generalDoc.GetString("CandidateWindowTextColor", ""));
            bool defaultFloatBar = _generalDoc.Strings.ContainsKey("ShouldShowFloatingBar")
                ? _generalDoc.GetBool("ShouldShowFloatingBar", true)
                : !_generalDoc.GetBool("ShouldUseSystemTray", false);
            _chkShowFloatingBar.Checked = defaultFloatBar;
            _chkTransparentBar.Checked = _generalDoc.GetBool("ShouldUseTransparentStatusBar", false);
            _chkFloatingInputBuffer.Checked = _generalDoc.GetBool("ShouldUseFloatingInputBuffer", false);
            _chkKeyboardFollowCursor.Checked = _generalDoc.GetBool("KeyboardFormShouldFollowCursor", true);
            _chkPlayErrorSound.Checked = _generalDoc.GetBool("ShouldPlaySoundOnTypingError", true);
            if (_previewPanel != null) _previewPanel.Invalidate();

            // Symbols & Snippets (deferred until Snippets tab or snippet helper is accessed)
            if (_builtInSnippetsLoaded)
            {
                LoadBuiltInCannedCategories();
                PopulateSnippetsList(null);
            }
            FitAllComboBoxes(measureG);
            }
            }
            finally
            {
                _suppressDirty = false;
                if (localBatch != null)
                {
                    WinFormsDpiHelper.ResumeSuspendedContainers(localBatch, false);
                    PerformLayout();
                    if (_activePage != null && !_activePage.IsDisposed) _activePage.PerformLayout();
                    if (ReferenceEquals(_activePage, _tabPhrases) && _phraseGrid != null && !_phraseGrid.IsDisposed)
                    {
                        _phraseGrid.PerformLayout();
                    }
                }
            }
        }

        public void SaveSettings()
        {
            SaveSettings(true);
        }

        private void SaveSettings(bool allowLiveLanguageRebuild)
        {
            if (_activePage == _tabGeneric)
            {
                CommitActiveGenericControlsToDoc();
            }

            // Collect suppressed modules from General -> Module Management checklist.
            var suppressed = new List<string>();
            string firstEnabledId = null;
            for (int i = 0; i < _chkModules.Items.Count; ++i)
            {
                var item = _chkModules.Items[i] as ModuleListItem;
                if (item == null) continue;
                if (_chkModules.GetItemChecked(i))
                {
                    if (firstEnabledId == null) firstEnabledId = item.Id;
                }
                else
                {
                    suppressed.Add(item.Id);
                }
            }
            if (firstEnabledId == null)
            {
                firstEnabledId = PlistStore.DefaultPrimaryInputMethod;
                suppressed.RemoveAll(x => string.Equals(x, firstEnabledId, StringComparison.OrdinalIgnoreCase));
            }
            _generalDoc.SetArray("ModulesSuppressedFromUI", suppressed);

            string chosenPrimary = SelectedComboKey(_cmbPrimaryIm, firstEnabledId);
            if (suppressed.Exists(x => string.Equals(x, chosenPrimary, StringComparison.OrdinalIgnoreCase)))
            {
                chosenPrimary = firstEnabledId;
            }
            string newLang = NormalizeUiLanguage(SelectedComboKey(_cmbUiLang, _lang));
            _generalDoc.SetString("PrimaryInputMethod", chosenPrimary);
            _generalDoc.SetString("InitialInputMode", SelectedComboKey(_cmbInitialMode, "Chinese"));
            _generalDoc.SetBool("IgnoreShiftAsAlphanumericModeToggleKey", !_chkShiftToggle.Checked);
            _generalDoc.SetBool("EnablesCapsLockAsAlphanumericModeToggle", _chkCapsLockAlpha.Checked);
            _generalDoc.SetBool("ToggleInputMethodWithControlBackslash", _chkCtrlBackslash.Checked);
            _generalDoc.SetString("OneKeyTriggerKey", SelectedComboKey(_cmbOneKeyTrigger, ""));
            _generalDoc.SetString("ChineseConverterToggleKey", SelectedComboKey(_cmbSimpToggleKey, ""));
            _generalDoc.SetString("RepeatLastCommitTextKey", SelectedComboKey(_cmbRepeatCommitKey, "g"));
            _generalDoc.SetString("UiLanguage", newLang);
            _generalDoc.SetString("OneDimensionalCandidatePanelStyle", SelectedComboKey(_cmbCandOrientation, "vertical"));
            _generalDoc.SetString("Win11ThemeMode", SelectedComboKey(_cmbTheme, "Auto"));
            _generalDoc.SetString("CandidateListFontSize", ((int)_numFontSize.Value).ToString());
            _generalDoc.SetString("HighlightColor", SelectedComboKey(_cmbHighlightColor, ""));
            _generalDoc.SetString("CandidateWindowBackgroundColor", SelectedComboKey(_cmbCandBgColor, ""));
            _generalDoc.SetString("CandidateWindowTextColor", SelectedComboKey(_cmbCandTextColor, ""));
            _generalDoc.SetBool("ShouldShowFloatingBar", _chkShowFloatingBar.Checked);
            _generalDoc.SetBool("ShouldUseTransparentStatusBar", _chkTransparentBar.Checked);
            _generalDoc.SetBool("ShouldUseFloatingInputBuffer", _chkFloatingInputBuffer.Checked);
            _generalDoc.SetBool("KeyboardFormShouldFollowCursor", _chkKeyboardFollowCursor.Checked);
            _generalDoc.SetBool("ShouldUseNotifyWindow", _chkShowNotify.Checked);
            _generalDoc.SetBool("ShouldPlaySoundOnTypingError", _chkPlayErrorSound.Checked);

            var outFilters = _generalDoc.GetArray("ActivatedOutputFilters");
            outFilters.RemoveAll(x => x == "ChineseCharacterConvertor-TC2SC");
            if (_chkSimplified.Checked) outFilters.Add("ChineseCharacterConvertor-TC2SC");
            _generalDoc.SetArray("ActivatedOutputFilters", outFilters);

            var aroundFilters = _generalDoc.GetArray("ActivatedAroundFilters");
            aroundFilters.RemoveAll(x => x == "AssociatedPhrase" || x == "BopomofoCorrection" || x.StartsWith("ReverseLookup-", StringComparison.Ordinal));
            if (_chkAssociatedPhrase.Checked) aroundFilters.Add("AssociatedPhrase");
            if (_chkBopomofoCorrection.Checked) aroundFilters.Add("BopomofoCorrection");
            string rev = SelectedComboKey(_cmbReverseLookup, "");
            if (!string.IsNullOrEmpty(rev)) aroundFilters.Add(rev);
            _generalDoc.SetArray("ActivatedAroundFilters", aroundFilters);

            string cantoSel = _cmbCantoSelKeys.SelectedItem != null ? _cmbCantoSelKeys.SelectedItem.ToString() : "1234567890";
            _cantoneseDoc.SetString("RomanizationScheme", SelectedComboKey(_cmbCantoScheme, "Yale"));
            _cantoneseDoc.SetBool("FuzzyLazySounds", _chkCantoFuzzy.Checked);
            _cantoneseDoc.SetBool("EnableInitialAbbreviations", _chkCantoAbbrev.Checked);
            _cantoneseDoc.SetString("CandidateSelectionKeys", cantoSel);
            _cantoneseDoc.SetBool("UseSpaceAsFirstCandidateSelectionKey",
                string.Equals(SelectedComboKey(_cmbCantoSpaceMode, "NextPage"), "SendCandidate", StringComparison.Ordinal));
            _cantoneseDoc.SetString("ComposingTextBufferSize", ((int)_numCantoBufferSize.Value).ToString());
            _cantoneseDoc.SetBool("UseDynamicFrequency", _chkCantoDynamicFreq.Checked);
            _cantoneseDoc.SetBool("AllowNumericToneInput", _chkCantoNumericTones.Checked);
            _cantoneseDoc.SetBool("ClearComposingTextWithEsc", _chkCantoEscClears.Checked);
            _cantoneseDoc.SetBool("ShiftKeyAlwaysCommitUppercaseCharacters", _chkCantoShiftUppercase.Checked);
            _cantoneseDoc.SetBool("MoveCursorAfterSelection", _chkCantoMoveCursor.Checked);

            string layout = SelectedComboKey(_cmbBpmfLayout, "Standard");
            string tradLayout = SelectedComboKey(_cmbTradBpmfLayout, "Standard");
            string selKeys = _cmbSelKeys.SelectedItem != null ? _cmbSelKeys.SelectedItem.ToString() : "123456789";
            _smartDoc.SetString("KeyboardLayout", layout);
            _smartDoc.SetString("CandidateSelectionKeys", selKeys);
            _smartDoc.SetString("ComposingTextBufferSize", ((int)_numBufferSize.Value).ToString());
            _smartDoc.SetBool("ShowCandidateListWithSpace", _chkSpaceShowsCand.Checked);
            _smartDoc.SetBool("ClearComposingTextWithEsc", _chkEscClears.Checked);
            _smartDoc.SetBool("ShiftKeyAlwaysCommitUppercaseCharacters", _chkShiftUppercase.Checked);
            _smartDoc.SetBool("MoveCursorAfterSelection", _chkMoveCursor.Checked);

            _tradDoc.SetString("KeyboardLayout", tradLayout);
            _tradDoc.SetString("CandidateSelectionKeys", selKeys);
            _tradDoc.SetString("UseCharactersSupportedByEncoding", _chkTradAllowNonBig5.Checked ? string.Empty : "BIG-5");

            PlistStore.SaveAtomic(PlistStore.PathForModule(_userDir), _generalDoc);
            PlistStore.SaveAtomic(PlistStore.PathForModule(_userDir, "SmartCantonese"), _cantoneseDoc);
            PlistStore.SaveAtomic(PlistStore.PathForModule(_userDir, "SmartMandarin"), _smartDoc);
            PlistStore.SaveAtomic(PlistStore.PathForModule(_userDir, "TraditionalMandarin"), _tradDoc);

            foreach (KeyValuePair<string, PlistDocument> kv in _genericDocs)
            {
                if (!string.IsNullOrEmpty(kv.Key) && kv.Value != null)
                {
                    PlistStore.SaveAtomic(PlistStore.PathForModule(_userDir, kv.Key), kv.Value);
                }
            }

            if (_userCannedDirty || File.Exists(PlistStore.PathForUserCannedMessages(_userDir)))
            {
                PlistStore.SaveUserCannedCategoriesAtomic(_userDir, _userCannedCategories);
                _userCannedDirty = false;
            }

            PlistStore.SignalConfigReload(_userDir);
            ClearDirty();

            if (allowLiveLanguageRebuild && !string.Equals(newLang, _lang, StringComparison.Ordinal))
            {
                if (IsHandleCreated && Visible)
                {
                    BeginInvoke((Action)(() =>
                    {
                        if (!IsDisposed && !Disposing)
                        {
                            RebuildUiForLanguageChange(newLang);
                        }
                    }));
                }
                else
                {
                    RebuildUiForLanguageChange(newLang);
                }
            }
        }

        private void RebuildUiForLanguageChange(string newLang)
        {
            if (string.Equals(newLang, _lang, StringComparison.Ordinal)) return;
            int activeIndex = _pages.IndexOf(_activePage);
            if (activeIndex < 0) activeIndex = 0;
            string savedFilter = _txtPhraseFilter != null ? _txtPhraseFilter.Text : string.Empty;
            string savedGenericId = _activeGenericModuleId;
            string savedCjGen = _cmbCjGeneration != null ? SelectedComboKey(_cmbCjGeneration, "5") : "5";
            string savedNewPhrase = _txtNewPhrase != null ? _txtNewPhrase.Text : string.Empty;
            string savedNewReading = _txtNewReading != null ? _txtNewReading.Text : string.Empty;
            string savedReadingMode = _cmbPhraseReadingMode != null ? SelectedComboKey(_cmbPhraseReadingMode, "Cantonese") : "Cantonese";
            bool savedUserEditedReading = _userEditedReading && (!string.IsNullOrWhiteSpace(savedNewPhrase) || !string.IsNullOrWhiteSpace(savedNewReading));
            string savedNewSnipCat = _txtNewSnippetCategory != null ? _txtNewSnippetCategory.Text : string.Empty;
            string savedNewSnipItem = _txtNewSnippetItem != null ? _txtNewSnippetItem.Text : string.Empty;
            UpdateCheckResult savedPendingUpdate = (_pendingUpdate != null && _pendingUpdate.Status == UpdateCheckStatus.UpdateAvailable)
                ? _pendingUpdate
                : null;
            AbortAndDetachUpdateOperation();

            List<Control> prevBatch = _activeLayoutBatch;
            _activeLayoutBatch = new List<Control>();
            SuspendBox(this);
            try
            {
                AcceptButton = null;
                CancelButton = null;
                var oldControls = new List<Control>();
                foreach (Control c in Controls) oldControls.Add(c);
                Controls.Clear();
                for (int i = 0; i < oldControls.Count; ++i)
                {
                    oldControls[i].Dispose();
                }

                for (int i = 0; i < _toolbarIcons.Count; ++i)
                {
                    if (_toolbarIcons[i] != null) _toolbarIcons[i].Dispose();
                }
                _toolbarIcons.Clear();
                _toolbarIconIds.Clear();
                _toolbarButtons.Clear();
                _pages.Clear();
                _activePage = null;
                if (_aboutEmblem != null)
                {
                    _aboutEmblem.Dispose();
                    _aboutEmblem = null;
                }
                _picAboutEmblem = null;
                _grpUpdate = null;
                _lblUpdateStatus = null;
                _prgUpdate = null;
                _btnCheckUpdate = null;
                _btnInstallUpdate = null;
                _btnReleaseNotes = null;

                List<Font> retiredFonts = _fonts.DetachAll();
                ResetFont();
                WinFormsDpiHelper.DisposeFontList(retiredFonts);
                _lang = newLang;
                _phraseGridLoaded = false;
                _builtInSnippetsLoaded = false;
                _snippetsListPopulated = false;
                _builtInCannedCategories.Clear();
                InitializeUi(true);
                PopulateControls();
                if (_cmbCjGeneration != null && !string.IsNullOrEmpty(savedCjGen))
                {
                    _suppressDirty = true;
                    try
                    {
                        SelectComboByKey(_cmbCjGeneration, savedCjGen);
                        RebindCangjieSimplexGeneration(savedCjGen);
                    }
                    finally
                    {
                        _suppressDirty = false;
                    }
                }
                WireDirtyHandlers();
                ClearDirty();
                if (_txtPhraseFilter != null && !string.IsNullOrEmpty(savedFilter))
                {
                    _txtPhraseFilter.Text = savedFilter;
                }
                _autoFillingReading = true;
                try
                {
                    if (_cmbPhraseReadingMode != null) SelectComboByKey(_cmbPhraseReadingMode, savedReadingMode);
                    _userEditedReading = savedUserEditedReading;
                    if (_txtNewPhrase != null) _txtNewPhrase.Text = savedNewPhrase;
                    if (_txtNewReading != null) _txtNewReading.Text = savedNewReading;
                }
                finally
                {
                    _autoFillingReading = false;
                }
                if (_txtNewSnippetCategory != null) _txtNewSnippetCategory.Text = savedNewSnipCat;
                if (_txtNewSnippetItem != null) _txtNewSnippetItem.Text = savedNewSnipItem;
                if (!string.IsNullOrEmpty(savedGenericId))
                {
                    PopulateGenericTabList(savedGenericId);
                }
                if (savedPendingUpdate != null)
                {
                    ApplyUpdateAvailableUi(savedPendingUpdate);
                }
                SelectPage(_pages[activeIndex < _pages.Count ? activeIndex : 0]);
            }
            finally
            {
                WinFormsDpiHelper.ResumeSuspendedContainers(_activeLayoutBatch, false);
                _activeLayoutBatch = prevBatch;
            }
            PerformLayout();
            if (_activePage != null && !_activePage.IsDisposed)
            {
                _activePage.PerformLayout();
            }
            if (ReferenceEquals(_activePage, _tabPhrases) && _phraseGrid != null && !_phraseGrid.IsDisposed)
            {
                _phraseGrid.PerformLayout();
            }
        }

        private void RefreshAfterCinInventoryChanged(string focusGenericModuleId, IEnumerable<string> newlyImportedIds = null)
        {
            CommitActiveGenericControlsToDoc();
            string curRev = SelectedComboKey(_cmbReverseLookup, string.Empty);
            string unsavedPrimary = SelectedComboKey(_cmbPrimaryIm, string.Empty);

            // Preserve unsaved General -> Module Management checkbox edits made in this dialog session.
            var unsavedSuppressed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < _chkModules.Items.Count; ++i)
            {
                var item = _chkModules.Items[i] as ModuleListItem;
                if (item != null && !_chkModules.GetItemChecked(i))
                {
                    unsavedSuppressed.Add(item.Id);
                }
            }

            _generalDoc = PlistStore.Load(PlistStore.PathForModule(_userDir));
            _installedGenericCins = CinHelper.DiscoverInstalledGenericCins(_userDir);

            // Preserve in-memory edits for built-in + still-installed tables and add defaults for newly imported tables.
            var activeIds = new HashSet<string>(StringComparer.Ordinal);
            List<CinTableInfo> allGeneric = GetAllConfigurableGenericModules();
            for (int i = 0; i < allGeneric.Count; ++i)
            {
                string id = allGeneric[i].ModuleId;
                activeIds.Add(id);
                if (!_genericDocs.ContainsKey(id))
                {
                    _genericDocs[id] = CinHelper.LoadOrCreateDefaultGenericPlist(_userDir, id);
                }
            }
            string cjKey = (!string.IsNullOrEmpty(_activeCjModuleId) && _genericDocs.ContainsKey(_activeCjModuleId))
                ? _activeCjModuleId
                : "Generic-cj5-hk-cin";
            string simKey = (!string.IsNullOrEmpty(_activeSimplexModuleId) && _genericDocs.ContainsKey(_activeSimplexModuleId))
                ? _activeSimplexModuleId
                : "Generic-simplex5-hk-cin";
            _cjDoc = _genericDocs[cjKey];
            _simplexDoc = _genericDocs[simKey];
            var staleKeys = new List<string>();
            foreach (string k in _genericDocs.Keys)
            {
                if (!activeIds.Contains(k)) staleKeys.Add(k);
            }
            for (int i = 0; i < staleKeys.Count; ++i)
            {
                _genericDocs.Remove(staleKeys[i]);
            }

            // Reconcile preserved in-memory suppression state with the updated module inventory:
            // drop removed module IDs and guarantee newly imported modules start enabled.
            var allValidIds = new HashSet<string>(activeIds, StringComparer.OrdinalIgnoreCase)
            {
                "SmartCantonese",
                "Generic-Relaxhk-cin",
                "SmartMandarin",
                "TraditionalMandarin",
                "Generic-cj5-hk-cin",
                "Generic-simplex5-hk-cin",
                "Generic-cj-cin",
                "Generic-simplex-cin",
                "Generic-stroke5-cin"
            };
            unsavedSuppressed.RemoveWhere(id => !allValidIds.Contains(id));
            if (!string.IsNullOrEmpty(focusGenericModuleId))
            {
                unsavedSuppressed.RemoveWhere(x => string.Equals(x, focusGenericModuleId, StringComparison.OrdinalIgnoreCase));
            }
            if (newlyImportedIds != null)
            {
                foreach (string importedId in newlyImportedIds)
                {
                    if (!string.IsNullOrEmpty(importedId))
                    {
                        unsavedSuppressed.RemoveWhere(x => string.Equals(x, importedId, StringComparison.OrdinalIgnoreCase));
                    }
                }
            }

            _generalDoc.SetArray("ModulesSuppressedFromUI", unsavedSuppressed);
            if (!string.IsNullOrEmpty(unsavedPrimary) &&
                allValidIds.Contains(unsavedPrimary) &&
                !unsavedSuppressed.Contains(unsavedPrimary))
            {
                _generalDoc.SetString("PrimaryInputMethod", unsavedPrimary);
            }

            bool prevSuppress = _suppressDirty;
            _suppressDirty = true;
            try
            {
                PopulateModuleManagementList();
                PopulateReverseLookupItems(curRev);
                PopulateGenericTabList(focusGenericModuleId);
            }
            finally
            {
                _suppressDirty = prevSuppress;
            }
        }

        private void ApplyCinInventoryRefreshPreservingDirty(
            string focusGenericModuleId,
            IEnumerable<string> newlyImportedIds,
            bool wasDirtyBeforeCin,
            bool selectGenericTab)
        {
            RefreshAfterCinInventoryChanged(focusGenericModuleId, newlyImportedIds);
            if (selectGenericTab)
            {
                SelectPage(_tabGeneric);
            }
            if (!wasDirtyBeforeCin)
            {
                ClearDirty();
            }
        }

        private void InstallCinDialog()
        {
            using (var ofd = new OpenFileDialog
            {
                Filter = "OpenVanilla Table (*.cin)|*.cin",
                Multiselect = true
            })
            {
                if (ofd.ShowDialog(this) == DialogResult.OK)
                {
                    bool wasDirtyBeforeCin = _isDirty;
                    var importedIds = new List<string>();
                    string lastId = null;
                    for (int i = 0; i < ofd.FileNames.Length; ++i)
                    {
                        CinTableInfo installed;
                        if (CinHelper.InstallCinInteractive(this, _userDir, ofd.FileNames[i], _lang, false, out installed) && installed != null)
                        {
                            importedIds.Add(installed.ModuleId);
                            lastId = installed.ModuleId;
                        }
                    }
                    if (!string.IsNullOrEmpty(lastId))
                    {
                        ApplyCinInventoryRefreshPreservingDirty(lastId, importedIds, wasDirtyBeforeCin, true);
                    }
                }
            }
        }

        private void RemoveSelectedGenericCinDialog()
        {
            ModuleListItem selected = _lstGenericModules.SelectedItem as ModuleListItem;
            if (selected == null || !CinHelper.HasUserInstalledCinFile(_userDir, selected.Id)) return;

            string prompt = T(
                "確定要移除自訂輸入法「" + selected.DisplayName + "」嗎？",
                "确定要移除自定义输入法“" + selected.DisplayName + "”吗？",
                "Remove custom Generic input method \"" + selected.DisplayName + "\"?");
            if (MessageBox.Show(this, prompt, "KeyKey", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            {
                return;
            }

            bool wasDirtyBeforeCin = _isDirty;
            if (CinHelper.RemoveInstalledCin(_userDir, selected.Id))
            {
                _genericDocs.Remove(selected.Id);
                ApplyCinInventoryRefreshPreservingDirty(null, null, wasDirtyBeforeCin, false);
            }
        }

        private static string FormatHumanReading(string rawReading)
        {
            if (string.IsNullOrEmpty(rawReading)) return string.Empty;
            string s = rawReading;
            if (s.StartsWith("粵:", StringComparison.Ordinal))
            {
                s = s.Substring(2);
            }
            return s.Replace(",", " ");
        }

        private void EnsurePhraseGridLoaded()
        {
            if (!_phraseGridLoaded)
            {
                RefreshPhraseGrid();
            }
        }

        private void RefreshPhraseGrid()
        {
            _phraseGridLoaded = true;
            _phraseGrid.SuspendLayout();
            try
            {
                _phraseGrid.Rows.Clear();
                if (_lblPhraseStatus != null)
                {
                    _lblPhraseStatus.Visible = false;
                    _lblPhraseStatus.Text = string.Empty;
                }
                string filter = _txtPhraseFilter != null ? (_txtPhraseFilter.Text ?? string.Empty).Trim() : string.Empty;
                int total = 0;
                int shown = 0;
                try
                {
                    KeyValuePair<string, string>[] allRows;
                    int count = PhraseNative.TryGetAllPhrases(_userPhraseDbPath, out allRows);
                    if (count < 0 || allRows == null)
                    {
                        throw new IOException("Unable to open user phrase database: " + _userPhraseDbPath);
                    }
                    total = count;
                    int templateHeight = _phraseGrid.RowTemplate != null
                        ? _phraseGrid.RowTemplate.Height
                        : Math.Max(24, S(28));
                    var builtRows = new List<DataGridViewRow>(allRows.Length);
                    for (int i = 0; i < allRows.Length; ++i)
                    {
                        string phraseVal = allRows[i].Key ?? string.Empty;
                        string readingVal = allRows[i].Value ?? string.Empty;
                        string displayReading = FormatHumanReading(readingVal);
                        if (!string.IsNullOrEmpty(filter) &&
                            phraseVal.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0 &&
                            readingVal.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0 &&
                            displayReading.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            continue;
                        }
                        DataGridViewRow row = _phraseGrid.RowTemplate != null
                            ? (DataGridViewRow)_phraseGrid.RowTemplate.Clone()
                            : new DataGridViewRow();
                        row.CreateCells(_phraseGrid, phraseVal, displayReading);
                        row.Height = templateHeight;
                        row.Tag = new PhraseRowKey(phraseVal, readingVal);
                        builtRows.Add(row);
                    }
                    if (builtRows.Count > 0)
                    {
                        _phraseGrid.Rows.AddRange(builtRows.ToArray());
                    }
                    shown = builtRows.Count;
                }
                catch (Exception ex)
                {
                    string errMsg = T("無法載入使用者詞庫：", "无法加载用户词库：", "Failed to load user phrase database: ") + ex.Message;
                    Console.Error.WriteLine("[KeyKeyPreferences] " + errMsg);
                    if (_lblPhraseStatus != null)
                    {
                        _lblPhraseStatus.Text = errMsg;
                        _lblPhraseStatus.Visible = true;
                    }
                }
                if (_lblPhraseCount != null)
                {
                    _lblPhraseCount.Text = string.IsNullOrEmpty(filter)
                        ? T("共 " + total + " 筆", "共 " + total + " 条", total + " phrases")
                        : T(shown + " / " + total + " 筆", shown + " / " + total + " 条", shown + " / " + total);
                }
            }
            finally
            {
                bool layoutNow = (_activeLayoutBatch == null);
                _phraseGrid.ResumeLayout(layoutNow);
                if (layoutNow)
                {
                    _phraseGrid.PerformLayout();
                    _phraseGrid.Invalidate();
                }
            }
        }

        private string GetActiveCantoneseScheme()
        {
            if (_cmbCantoScheme != null)
            {
                return SelectedComboKey(_cmbCantoScheme, _cantoneseDoc != null ? _cantoneseDoc.GetString("RomanizationScheme", "Yale") : "Yale");
            }
            return _cantoneseDoc != null ? _cantoneseDoc.GetString("RomanizationScheme", "Yale") : "Yale";
        }

        private void AutoFillReadingsSilent()
        {
            string phrase = (_txtNewPhrase.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(phrase)) return;
            bool preferCantonese = _cmbPhraseReadingMode == null ||
                                   !string.Equals(SelectedComboKey(_cmbPhraseReadingMode, "Cantonese"), "Bopomofo", StringComparison.Ordinal);
            string activeScheme = GetActiveCantoneseScheme();
            bool usedCanonicalFallback = false;
            var parts = new List<string>();
            for (int i = 0; i < phrase.Length; ++i)
            {
                string glyph;
                if (char.IsHighSurrogate(phrase[i]) && i + 1 < phrase.Length && char.IsLowSurrogate(phrase[i + 1]))
                {
                    glyph = phrase.Substring(i, 2);
                    ++i;
                }
                else
                {
                    glyph = phrase[i].ToString();
                }

                string[] readings = preferCantonese
                    ? LookupCharReadingsCached("@CANTO_SCHEME:" + activeScheme + ":" + glyph)
                    : LookupCharReadingsCached(glyph);
                if (preferCantonese && readings.Length == 0)
                {
                    readings = LookupCharReadingsCached("@CANTO:" + glyph);
                    if (readings.Length > 0)
                    {
                        usedCanonicalFallback = true;
                    }
                }
                if (readings.Length > 0)
                {
                    string r = readings[0];
                    if (r.StartsWith("粵:", StringComparison.Ordinal))
                    {
                        r = r.Substring(2);
                    }
                    parts.Add(r);
                }
            }
            if (parts.Count > 0)
            {
                _autoFilledCantoScheme = preferCantonese
                    ? (usedCanonicalFallback ? "Jyutping" : activeScheme)
                    : null;
                _autoFillingReading = true;
                try
                {
                    _txtNewReading.Text = string.Join(" ", parts.ToArray());
                }
                finally
                {
                    _autoFillingReading = false;
                }
            }
        }

        private void AddUserPhrase()
        {
            string phrase = (_txtNewPhrase.Text ?? "").Trim();
            string reading = (_txtNewReading.Text ?? "").Trim();
            if (string.IsNullOrEmpty(phrase) || string.IsNullOrEmpty(reading))
            {
                if (_lblPhraseStatus != null)
                {
                    _lblPhraseStatus.Text = T("請輸入詞彙與讀音。", "请输入词汇与读音。", "Enter both phrase and reading.");
                    _lblPhraseStatus.Visible = true;
                }
                return;
            }

            bool preferCantonese = _cmbPhraseReadingMode == null ||
                                   !string.Equals(SelectedComboKey(_cmbPhraseReadingMode, "Cantonese"), "Bopomofo", StringComparison.Ordinal);
            bool hasAsciiLetter = false;
            for (int i = 0; i < reading.Length; ++i)
            {
                char ch = reading[i];
                if ((ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z'))
                {
                    hasAsciiLetter = true;
                    break;
                }
            }

            int added = 0;
            if (preferCantonese && hasAsciiLetter && !reading.Contains(":") && !reading.Contains("\uFF1A"))
            {
                string effectiveScheme = (!_userEditedReading && !string.IsNullOrEmpty(_autoFilledCantoScheme))
                    ? _autoFilledCantoScheme
                    : GetActiveCantoneseScheme();
                string schemePrefix = effectiveScheme.ToLowerInvariant() + ":";
                added = PhraseNative.KeyKeyPhrase_AddOrUpdate(_userPhraseDbPath, phrase, schemePrefix + reading);
            }
            if (added == 0)
            {
                added = PhraseNative.KeyKeyPhrase_AddOrUpdate(_userPhraseDbPath, phrase, reading);
            }

            if (added != 0)
            {
                _userEditedReading = false;
                _autoFilledCantoScheme = null;
                _autoFillingReading = true;
                try
                {
                    _txtNewPhrase.Clear();
                    _txtNewReading.Clear();
                }
                finally
                {
                    _autoFillingReading = false;
                }
                RefreshPhraseGrid();
                PlistStore.SignalConfigReload(_userDir);
                _txtNewPhrase.Focus();
            }
            else
            {
                if (_lblPhraseStatus != null)
                {
                    _lblPhraseStatus.Text = T("無法新增詞彙，請檢查讀音格式或確認詞庫可寫入。", "无法新增词汇，请检查读音格式或确认词库可写入。", "Unable to add phrase. Check the reading format and database permissions.");
                    _lblPhraseStatus.Visible = true;
                }
            }
        }

        private void DeleteSelectedPhrase()
        {
            if (_phraseGrid.SelectedRows.Count == 0) return;
            DataGridViewRow selectedRow = _phraseGrid.SelectedRows[0];
            var key = selectedRow.Tag as PhraseRowKey;
            string phrase = key != null ? key.Phrase : Convert.ToString(selectedRow.Cells[0].Value);
            string reading = key != null ? key.Reading : Convert.ToString(selectedRow.Cells[1].Value);
            if (string.IsNullOrEmpty(phrase) || string.IsNullOrEmpty(reading)) return;

            if (PhraseNative.KeyKeyPhrase_DeletePhrase(_userPhraseDbPath, phrase, reading) != 0)
            {
                RefreshPhraseGrid();
                PlistStore.SignalConfigReload(_userDir);
            }
            else
            {
                string errMsg = T("無法刪除選取的詞彙（可能已被移除）。", "无法删除选中的词汇（可能已被移除）。", "Unable to delete selected phrase (it may have already been removed).");
                RefreshPhraseGrid();
                if (_lblPhraseStatus != null)
                {
                    _lblPhraseStatus.Text = errMsg;
                    _lblPhraseStatus.Visible = true;
                }
            }
        }

        private void ImportPhrases()
        {
            using (var ofd = new OpenFileDialog { Filter = "Phrase Files (KeyKey / McBopomofo / vChewing / TSV)|*.txt;*.tsv|All Files (*.*)|*.*" })
            {
                if (ofd.ShowDialog(this) == DialogResult.OK)
                {
                    if (PhraseNative.KeyKeyPhrase_ImportFile(_userPhraseDbPath, ofd.FileName) != 0)
                    {
                        RefreshPhraseGrid();
                        PlistStore.SignalConfigReload(_userDir);
                    }
                    else
                    {
                        string errMsg = T(
                            "匯入使用者詞彙失敗，請確認檔案為有效的 KeyKey、小麥注音、威注音或 TSV 詞庫格式。",
                            "导入用户词汇失败，请确认文件为有效的 KeyKey、小麦注音、威注音或 TSV 词库格式。",
                            "Failed to import user phrases. Verify that the file is a valid KeyKey, McBopomofo, vChewing, or TSV phrase file.");
                        if (_lblPhraseStatus != null)
                        {
                            _lblPhraseStatus.Text = errMsg;
                            _lblPhraseStatus.Visible = true;
                        }
                        MessageBox.Show(this, errMsg, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                }
            }
        }

        private void ExportPhrases()
        {
            using (var sfd = new SaveFileDialog { Filter = "Text Files (*.txt)|*.txt", FileName = "KeyKeyUserPhrases.txt" })
            {
                if (sfd.ShowDialog(this) == DialogResult.OK)
                {
                    if (PhraseNative.KeyKeyPhrase_ExportFile(_userPhraseDbPath, sfd.FileName) == 0)
                    {
                        string errMsg = T(
                            "匯出使用者詞彙失敗，請確認目標路徑是否可寫入。",
                            "导出用户词汇失败，请确认目标路径是否可写入。",
                            "Failed to export user phrases. Verify that the destination path is writable.");
                        if (_lblPhraseStatus != null)
                        {
                            _lblPhraseStatus.Text = errMsg;
                            _lblPhraseStatus.Visible = true;
                        }
                        MessageBox.Show(this, errMsg, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                    else if (_lblPhraseStatus != null)
                    {
                        _lblPhraseStatus.Visible = false;
                        _lblPhraseStatus.Text = string.Empty;
                    }
                }
            }
        }

        public static bool InstallCinFile(string userDir, string sourcePath)
        {
            CinTableInfo installed;
            string err;
            if (!CinHelper.InstallCinHeadless(userDir, sourcePath, out installed, out err))
            {
                Console.Error.WriteLine("[KeyKeyPreferences] Failed to install .cin table: " + err);
                return false;
            }
            return true;
        }

        // Programmatic UI hooks used by `--self-test` to verify Module Management & Generic tab end-to-end.
        public bool SetModuleEnabledForTest(string moduleId, bool enabled)
        {
            for (int i = 0; i < _moduleListIds.Count; ++i)
            {
                if (string.Equals(_moduleListIds[i], moduleId, StringComparison.Ordinal))
                {
                    _chkModules.SetItemChecked(i, enabled);
                    return _chkModules.GetItemChecked(i) == enabled;
                }
            }
            return false;
        }

        public bool IsModuleEnabledForTest(string moduleId)
        {
            for (int i = 0; i < _moduleListIds.Count; ++i)
            {
                if (string.Equals(_moduleListIds[i], moduleId, StringComparison.Ordinal))
                {
                    return _chkModules.GetItemChecked(i);
                }
            }
            return false;
        }

        public bool InstallCinAndRefreshForTest(string sourcePath)
        {
            CinTableInfo installed;
            string err;
            if (!CinHelper.InstallCinHeadless(_userDir, sourcePath, out installed, out err) || installed == null)
            {
                return false;
            }
            RefreshAfterCinInventoryChanged(installed.ModuleId, new[] { installed.ModuleId });
            return true;
        }

        public void SetCtrlBackslashToggleForTest(bool enabled)
        {
            _chkCtrlBackslash.Checked = enabled;
        }

        public bool SelectGenericModuleForTest(string moduleId)
        {
            for (int i = 0; i < _lstGenericModules.Items.Count; ++i)
            {
                var item = _lstGenericModules.Items[i] as ModuleListItem;
                if (item != null && string.Equals(item.Id, moduleId, StringComparison.Ordinal))
                {
                    _lstGenericModules.SelectedIndex = i;
                    return true;
                }
            }
            return false;
        }

        public void SetSelectedGenericOptionsForTest(
            int maxLen,
            bool commitAtMax,
            bool dynamicFreq,
            bool clearOnError,
            bool autoCompose,
            bool spaceFirst,
            string matchOne,
            string matchZeroOrMore)
        {
            _numGenMaxLen.Value = Math.Max(_numGenMaxLen.Minimum, Math.Min(_numGenMaxLen.Maximum, maxLen));
            _chkGenCommitAtMax.Checked = commitAtMax;
            _chkGenDynamicFreq.Checked = dynamicFreq;
            _chkGenClearOnError.Checked = clearOnError;
            _chkGenAutoCompose.Checked = autoCompose;
            _chkGenSpaceFirst.Checked = spaceFirst;
            _txtGenMatchOne.Text = matchOne ?? string.Empty;
            _txtGenMatchMore.Text = matchZeroOrMore ?? string.Empty;
            CommitActiveGenericControlsToDoc();
        }

        public void SetShiftUppercaseForTest(bool enabled)
        {
            _chkShiftUppercase.Checked = enabled;
        }

        public void SetOneKeyTriggerForTest(string trigger)
        {
            SelectComboByKey(_cmbOneKeyTrigger, trigger ?? string.Empty);
        }

        public void SetRepeatCommitKeyForTest(string key)
        {
            SelectComboByKey(_cmbRepeatCommitKey, key ?? string.Empty);
        }

        public void SetChineseConverterToggleKeyForTest(string key)
        {
            SelectComboByKey(_cmbSimpToggleKey, string.IsNullOrEmpty(key) ? string.Empty : key.Trim().ToLowerInvariant());
        }

        public void SetUiLanguageForTest(string lang)
        {
            SelectComboByKey(_cmbUiLang, NormalizeUiLanguage(lang));
        }

        public int GetActivePageIndexForTest()
        {
            return _pages.IndexOf(_activePage);
        }

        public int SetPhraseFilterForTest(string filter)
        {
            if (_txtPhraseFilter == null) return -1;
            _txtPhraseFilter.Text = filter ?? string.Empty;
            RefreshPhraseGrid();
            return _phraseGrid != null ? _phraseGrid.Rows.Count : 0;
        }

        public bool TestAutoPhraseReadingAndAddForTest()
        {
            if (_txtNewPhrase == null || _txtNewReading == null || _phraseGrid == null) return false;
            SelectPage(_tabPhrases);
            SelectComboByKey(_cmbPhraseReadingMode, "Cantonese");
            _txtNewPhrase.Text = "\u5514\u8A72"; // 唔該
            string autoReading = (_txtNewReading.Text ?? string.Empty).Trim();
            if (File.Exists(_systemDbPath))
            {
                if (string.IsNullOrEmpty(autoReading) || autoReading.Contains("\u7CB5:"))
                {
                    return false;
                }
            }
            else
            {
                _txtNewReading.Text = "m goi";
            }
            AddUserPhrase();
            if (_phraseGrid.Rows.Count < 1) return false;
            if (_phraseGrid.RowTemplate != null && _phraseGrid.Rows[0].Height != _phraseGrid.RowTemplate.Height) return false;
            int filteredMatch = SetPhraseFilterForTest("\u5514\u8A72");
            int filteredMiss = SetPhraseFilterForTest("no_such_phrase_xyz");
            SetPhraseFilterForTest(string.Empty);
            bool storedAsCantonese = false;
            for (int r = 0; r < _phraseGrid.Rows.Count; ++r)
            {
                if (string.Equals(Convert.ToString(_phraseGrid.Rows[r].Cells[0].Value), "\u5514\u8A72", StringComparison.Ordinal))
                {
                    var key = _phraseGrid.Rows[r].Tag as PhraseRowKey;
                    storedAsCantonese = (key != null && !string.IsNullOrEmpty(key.Reading) && key.Reading.StartsWith("\u7CB5:", StringComparison.Ordinal));
                    _phraseGrid.ClearSelection();
                    _phraseGrid.Rows[r].Selected = true;
                    DeleteSelectedPhrase();
                    break;
                }
            }
            return storedAsCantonese && filteredMatch == 1 && filteredMiss == 0;
        }

        public bool TestInlineEnterSafetyForTest()
        {
            if (!HandleInlineEnterOnControl(_txtPhraseFilter)) return false;
            _txtNewSnippetCategory.Text = "EnterSafeCat";
            if (!HandleInlineEnterOnControl(_txtNewSnippetCategory)) return false;
            _txtNewSnippetItem.Text = "EnterSafeItem";
            if (!HandleInlineEnterOnControl(_txtNewSnippetItem)) return false;
            RemoveSelectedSnippetCategory();
            ClearDirty();
            _userCannedDirty = false;
            return true;
        }

        public void SetPlayErrorSoundForTest(bool enabled)
        {
            _chkPlayErrorSound.Checked = enabled;
        }

        public void SetShowFloatingBarForTest(bool enabled)
        {
            _chkShowFloatingBar.Checked = enabled;
        }

        public bool TestCoreKeyKeyParityUiForTest()
        {
            // 1. Shift / Caps Lock mutual exclusion
            bool origShift = _chkShiftToggle.Checked;
            bool origCaps = _chkCapsLockAlpha.Checked;
            _chkCapsLockAlpha.Checked = true;
            if (_chkShiftToggle.Checked) return false;
            _chkShiftToggle.Checked = true;
            if (_chkCapsLockAlpha.Checked) return false;
            _chkShiftToggle.Checked = origShift;
            _chkCapsLockAlpha.Checked = origCaps;

            // 2. Cangjie & Quick independent Gen 5 vs Gen 3 editing (zero blind cross-generation overwrite)
            SelectPage(_tabCangjieSimplex);
            SelectComboByKey(_cmbCjGeneration, "5");
            string origPunct5 = SelectedComboKey(_cmbCjPunctStyle, "");
            bool origCjBig5 = _chkCjAllowNonBig5.Checked;
            bool origSimBig5 = _chkSimplexAllowNonBig5.Checked;
            string origPunct3 = _genericDocs["Generic-cj-cin"].GetString("UseOverrideTable", "");
            string origCj3Enc = _genericDocs["Generic-cj-cin"].GetString("UseCharactersSupportedByEncoding", "");
            string origSim3Enc = _genericDocs["Generic-simplex-cin"].GetString("UseCharactersSupportedByEncoding", "");
            SelectComboByKey(_cmbCjPunctStyle, "Punctuations-cj-mixedwidth-cin");
            _chkCjAllowNonBig5.Checked = false;
            _chkSimplexAllowNonBig5.Checked = false;
            bool gen5Isolated =
                _genericDocs["Generic-cj5-hk-cin"].GetString("UseOverrideTable", "") == "Punctuations-cj-mixedwidth-cin" &&
                _genericDocs["Generic-cj-cin"].GetString("UseOverrideTable", "") == origPunct3 &&
                _genericDocs["Generic-cj5-hk-cin"].GetString("UseCharactersSupportedByEncoding", "") == "BIG-5" &&
                _genericDocs["Generic-simplex5-hk-cin"].GetString("UseCharactersSupportedByEncoding", "") == "BIG-5" &&
                _genericDocs["Generic-cj-cin"].GetString("UseCharactersSupportedByEncoding", "") == origCj3Enc &&
                _genericDocs["Generic-simplex-cin"].GetString("UseCharactersSupportedByEncoding", "") == origSim3Enc;
            SelectComboByKey(_cmbCjPunctStyle, origPunct5);
            _chkCjAllowNonBig5.Checked = origCjBig5;
            _chkSimplexAllowNonBig5.Checked = origSimBig5;
            if (!gen5Isolated) return false;

            SelectComboByKey(_cmbCjGeneration, "3");
            if (_chkSimplexDynamicFreq.Checked) return false; // Classic Quick 3 defaults to fixed order
            SelectComboByKey(_cmbCjPunctStyle, "Punctuations-cj-halfwidth-cin");
            bool gen3UpdatedOnlyGen3 =
                _genericDocs["Generic-cj-cin"].GetString("UseOverrideTable", "") == "Punctuations-cj-halfwidth-cin" &&
                _genericDocs["Generic-cj5-hk-cin"].GetString("UseOverrideTable", "") == origPunct5;
            SelectComboByKey(_cmbCjPunctStyle, origPunct3);
            SelectComboByKey(_cmbCjGeneration, "5");
            if (!gen3UpdatedOnlyGen3) return false;

            // 3. Independent TraditionalMandarin layout & BopomofoCorrection & Appearance toggles
            SelectPage(_tabPhonetic);
            SelectComboByKey(_cmbBpmfLayout, "ETen");
            SelectComboByKey(_cmbTradBpmfLayout, "Hsu");
            _chkTradAllowNonBig5.Checked = false;
            _chkBopomofoCorrection.Checked = true;
            SelectPage(_tabAppearance);
            _chkTransparentBar.Checked = true;
            _chkFloatingInputBuffer.Checked = true;
            _chkKeyboardFollowCursor.Checked = false;
            SelectComboByKey(_cmbHighlightColor, "Blue");
            SelectComboByKey(_cmbCandBgColor, "Black");
            SelectComboByKey(_cmbCandTextColor, "White");

            // 4. EditPhraseDialog creation & polyphone ComboBox population
            using (Form editDlg = CreateEditPhraseDialog(new PhraseRowKey("\u597D\u884C", "\u7CB5:hou,haang")))
            {
                if (editDlg == null) return false;
            }
            return true;
        }

        public void DumpUiAuditPngsForTest(string outDir, string prefix = null)
        {
            Directory.CreateDirectory(outDir);
            string pfx = !string.IsNullOrEmpty(prefix)
                ? prefix
                : (string.Equals(_lang, "en", StringComparison.OrdinalIgnoreCase) ? "prefs_en_150_" : "prefs_150_");
            string[] names = new[]
            {
                pfx + "tab0_general.png",
                pfx + "tab1_cantonese.png",
                pfx + "tab2_cangjie.png",
                pfx + "tab3_generic.png",
                pfx + "tab4_phonetic.png",
                pfx + "tab5_phrases.png",
                pfx + "tab6_snippets.png",
                pfx + "tab7_appearance.png",
                pfx + "tab8_about.png"
            };
            try
            {
                WinFormsDpiHelper.PrepareOffScreenForLayoutTest(this);
                for (int i = 0; i < _pages.Count && i < names.Length; ++i)
                {
                    SelectPageByIndexForTest(i);
                    PerformLayout();
                    Application.DoEvents();
                    using (var bmp = new Bitmap(Width, Height))
                    {
                        DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
                        bmp.Save(Path.Combine(outDir, names[i]), System.Drawing.Imaging.ImageFormat.Png);
                    }
                }
                // Also capture Tab 8 in Update Available state (v1.0.7) for visual audit of all 3 update buttons
                SelectPage(_tabAbout);
                SetSimulatedUpdateAvailableForTest("1.0.7", "https://github.com/keithligh/KeyKeyWin/releases/tag/v1.0.7");
                PerformLayout();
                Application.DoEvents();
                using (var bmp = new Bitmap(Width, Height))
                {
                    DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
                    bmp.Save(Path.Combine(outDir, pfx + "tab8_about_update_available.png"), System.Drawing.Imaging.ImageFormat.Png);
                }
                ResetUpdateUiForTest();
                using (Form editDlg = CreateEditPhraseDialog(new PhraseRowKey("\u771F\u4FC2", "\u7CB5:zan,hai")))
                {
                    try
                    {
                        WinFormsDpiHelper.PrepareOffScreenForLayoutTest(editDlg);
                        editDlg.PerformLayout();
                        Application.DoEvents();
                        using (var bmp = new Bitmap(editDlg.Width, editDlg.Height))
                        {
                            editDlg.DrawToBitmap(bmp, new Rectangle(0, 0, editDlg.Width, editDlg.Height));
                            bmp.Save(Path.Combine(outDir, pfx + "edit_phrase_dialog.png"), System.Drawing.Imaging.ImageFormat.Png);
                        }
                    }
                    finally
                    {
                        editDlg.Hide();
                    }
                }
                WinFormsDpiHelper.DpiFontBag unusedExclFonts;
                using (Form exclDlg = CreateExcludedPhrasesDialog(out unusedExclFonts))
                {
                    try
                    {
                        WinFormsDpiHelper.PrepareOffScreenForLayoutTest(exclDlg);
                        exclDlg.PerformLayout();
                        Application.DoEvents();
                        using (var bmp = new Bitmap(exclDlg.Width, exclDlg.Height))
                        {
                            exclDlg.DrawToBitmap(bmp, new Rectangle(0, 0, exclDlg.Width, exclDlg.Height));
                            bmp.Save(Path.Combine(outDir, pfx + "excluded_phrases_dialog.png"), System.Drawing.Imaging.ImageFormat.Png);
                        }
                    }
                    finally
                    {
                        exclDlg.Hide();
                    }
                }
            }
            finally
            {
                Hide();
            }
        }

        public void DumpLiveRescaledCrit02PngsForTest(string outDir, string tag)
        {
            Directory.CreateDirectory(outDir);
            try
            {
                WinFormsDpiHelper.PrepareOffScreenForLayoutTest(this);

                // Capture ExcludedPhrasesDialog after genuine live 1.0x -> 1.5x DPI rescale (CRIT-02 surface #2)
                WinFormsDpiHelper.DpiFontBag exclFonts;
                using (Form exclDlg = CreateExcludedPhrasesDialog(out exclFonts))
                {
                    try
                    {
                        WinFormsDpiHelper.PrepareOffScreenForLayoutTest(exclDlg);
                        float exclScale = 1.0f;
                        WinFormsDpiHelper.RescaleFormForTest(exclDlg, 1.0f, 1.5f, ref exclScale, exclFonts, 460, 320, null);
                        exclDlg.PerformLayout();
                        Application.DoEvents();
                        using (var bmp = new Bitmap(Math.Max(1, exclDlg.Width), Math.Max(1, exclDlg.Height)))
                        {
                            exclDlg.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
                            bmp.Save(Path.Combine(outDir, "prefs_" + tag + "_rescaled_100_to_150_excluded_phrases.png"), System.Drawing.Imaging.ImageFormat.Png);
                        }
                    }
                    finally
                    {
                        exclDlg.Hide();
                    }
                }

                // Capture Tab 5 (_phraseGrid) after genuine live 1.0x -> 1.5x DPI rescale (CRIT-02 surface #1)
                WinFormsDpiHelper.RescaleFormForTest(this, 1.0f, 1.5f, ref _dpiScale, _fonts, 840, 620, () =>
                {
                    RefreshDpiBitmaps();
                    FitAllComboBoxes();
                    FitModuleListExactRows();
                    if (_previewPanel != null) _previewPanel.Invalidate();
                });
                SelectPageByIndexForTest(5);
                PerformLayout();
                Application.DoEvents();
                using (var bmp = new Bitmap(Math.Max(1, Width), Math.Max(1, Height)))
                {
                    DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
                    bmp.Save(Path.Combine(outDir, "prefs_" + tag + "_rescaled_100_to_150_tab5_phrases.png"), System.Drawing.Imaging.ImageFormat.Png);
                }
            }
            finally
            {
                Hide();
            }
        }

        public void SetCantoneseAdvancedForTest(bool dynamicFreq, bool numericTones)
        {
            _chkCantoDynamicFreq.Checked = dynamicFreq;
            _chkCantoNumericTones.Checked = numericTones;
        }

        public void SetCantoneseSpaceModeForTest(bool sendFirst)
        {
            SelectComboByKey(_cmbCantoSpaceMode, sendFirst ? "SendCandidate" : "NextPage");
        }

        public void SelectCangjieGenerationForTest(string gen)
        {
            SelectComboByKey(_cmbCjGeneration, string.Equals(gen, "3", StringComparison.Ordinal) ? "3" : "5");
        }

        public bool IsCangjieGenerationBoundToForTest(string expectedGen)
        {
            bool wantGen3 = string.Equals(expectedGen, "3", StringComparison.Ordinal);
            string wantCjId = wantGen3 ? "Generic-cj-cin" : "Generic-cj5-hk-cin";
            string wantSimId = wantGen3 ? "Generic-simplex-cin" : "Generic-simplex5-hk-cin";
            return SelectedComboKey(_cmbCjGeneration, "") == (wantGen3 ? "3" : "5") &&
                   string.Equals(_activeCjModuleId, wantCjId, StringComparison.Ordinal) &&
                   string.Equals(_activeSimplexModuleId, wantSimId, StringComparison.Ordinal) &&
                   _genericDocs.ContainsKey(wantCjId) && ReferenceEquals(_cjDoc, _genericDocs[wantCjId]) &&
                   _genericDocs.ContainsKey(wantSimId) && ReferenceEquals(_simplexDoc, _genericDocs[wantSimId]);
        }

        public bool SelectPageByIndexForTest(int index)
        {
            if (index < 0 || index >= _pages.Count) return false;
            SelectPage(_pages[index]);
            return _activePage == _pages[index];
        }

        public bool IsApplyEnabledForTest()
        {
            return _isDirty && _btnApply != null && _btnApply.Enabled;
        }

        public void SetCantoneseOptionsForTest(string scheme, bool fuzzy, bool abbrev)
        {
            SelectComboByKey(_cmbCantoScheme, string.IsNullOrEmpty(scheme) ? "Yale" : scheme);
            _chkCantoFuzzy.Checked = fuzzy;
            _chkCantoAbbrev.Checked = abbrev;
        }

        public void SetReverseLookupForTest(string reverseLookupId)
        {
            SelectComboByKey(_cmbReverseLookup, reverseLookupId ?? string.Empty);
        }

        public bool IsPhraseGridLoadedForTest()
        {
            return _phraseGridLoaded;
        }

        public bool AreBuiltInSnippetsLoadedForTest()
        {
            return _builtInSnippetsLoaded;
        }

        public void AddUserCannedSnippetForTest(string categoryName, bool isButtonList, string snippetText)
        {
            EnsureBuiltInSnippetsLoaded();
            CannedCategoryEntry cat = null;
            for (int i = 0; i < _userCannedCategories.Count; ++i)
            {
                if (string.Equals(_userCannedCategories[i].Name, categoryName, StringComparison.Ordinal))
                {
                    cat = _userCannedCategories[i];
                    break;
                }
            }
            if (cat == null)
            {
                cat = new CannedCategoryEntry(categoryName, isButtonList);
                _userCannedCategories.Add(cat);
            }
            cat.IsButtonList = isButtonList;
            if (!string.IsNullOrEmpty(snippetText))
                cat.Items.Add(snippetText);
            _userCannedDirty = true;
            MarkDirty();
            PopulateSnippetsList(categoryName);
        }

        public bool TestToolbarArrowNavigationForTest()
        {
            if (_toolbarButtons.Count < 2) return false;
            IntPtr formHandle = Handle;
            if (formHandle == IntPtr.Zero) return false;
            for (int i = 0; i < _toolbarButtons.Count; ++i)
            {
                if (_toolbarButtons[i].Handle == IntPtr.Zero) return false;
            }
            ToolbarTabButton first = _toolbarButtons[0];
            if (!first.AcceptsInputKeyForTest(Keys.Right) ||
                !first.AcceptsInputKeyForTest(Keys.Left) ||
                first.AcceptsInputKeyForTest(Keys.Tab))
            {
                return false;
            }
            SelectPage(_pages[0]);
            Program.SendKeyDownForTest(first.Handle, Keys.Right);
            if (_activePage != _pages[1])
            {
                return false;
            }
            Program.SendKeyDownForTest(_toolbarButtons[1].Handle, Keys.Left);
            return _activePage == _pages[0];
        }

        public bool TestSnippetDirtyStateForTest()
        {
            ClearDirty();
            if (IsApplyEnabledForTest()) return false;

            // Unsuccessful/no-op snippet add must NOT mark the form dirty.
            _txtNewSnippetItem.Text = "   ";
            AddSnippetItem();
            if (IsApplyEnabledForTest()) return false;

            // Add category -> dirty
            _txtNewSnippetCategory.Text = "SelfTestCat";
            AddSnippetCategory();
            if (!IsApplyEnabledForTest()) return false;

            // Add two items -> dirty
            ClearDirty();
            _txtNewSnippetItem.Text = "Alpha";
            AddSnippetItem();
            if (!IsApplyEnabledForTest()) return false;

            ClearDirty();
            _txtNewSnippetItem.Text = "Beta";
            AddSnippetItem();
            if (!IsApplyEnabledForTest()) return false;

            // Out-of-bounds move (index 0 up) -> no-op must NOT mark dirty
            ClearDirty();
            _lstSnippetItems.SelectedIndex = 0;
            MoveSelectedSnippetItem(-1);
            if (IsApplyEnabledForTest()) return false;

            // Valid reorder (index 1 up) -> dirty
            _lstSnippetItems.SelectedIndex = 1;
            MoveSelectedSnippetItem(-1);
            if (!IsApplyEnabledForTest()) return false;

            // Delete item -> dirty
            ClearDirty();
            _lstSnippetItems.SelectedIndex = 0;
            RemoveSelectedSnippetItem();
            if (!IsApplyEnabledForTest()) return false;

            // Remove category -> dirty
            ClearDirty();
            RemoveSelectedSnippetCategory();
            if (!IsApplyEnabledForTest()) return false;

            ClearDirty();
            _userCannedDirty = false;
            return true;
        }

        public bool TestSandboxAndPreviewForTest()
        {
            if (_txtLiveSandbox == null || !_txtLiveSandbox.Multiline || !_txtLiveSandbox.AcceptsReturn)
            {
                return false;
            }
            if (_previewPanel == null)
            {
                return false;
            }
            string origTheme = SelectedComboKey(_cmbTheme, "Auto");
            string origOrient = SelectedComboKey(_cmbCandOrientation, "vertical");
            decimal origFont = _numFontSize.Value;
            bool wasDirty = _isDirty;
            _suppressDirty = true;
            try
            {
                string[] themes = new[] { "Auto", "Dark", "Light", "Classic" };
                bool[] orientations = new[] { false, true };
                foreach (string t in themes)
                {
                    SelectComboByKey(_cmbTheme, t);
                    foreach (bool h in orientations)
                    {
                        SelectComboByKey(_cmbCandOrientation, h ? "horizontal" : "vertical");
                        _numFontSize.Value = 24;
                        using (var bmp = new Bitmap(420, 180))
                        {
                            _previewPanel.Size = new Size(420, 180);
                            _previewPanel.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
                        }
                    }
                }
                SelectComboByKey(_cmbTheme, origTheme);
                SelectComboByKey(_cmbCandOrientation, origOrient);
                _numFontSize.Value = origFont;
            }
            finally
            {
                _suppressDirty = false;
                if (!wasDirty) ClearDirty();
            }
            return true;
        }

        public bool TestKeyKeySoulAndHkFidelityUiForTest()
        {
            // 1. Verify HK-first toolbar order & icon ID mapping (index 5 stays Phrases)
            if (_pages.Count != 9 || _pages[0] != _tabGeneral || _pages[1] != _tabCantonese ||
                _pages[2] != _tabCangjieSimplex || _pages[3] != _tabGeneric || _pages[4] != _tabPhonetic ||
                _pages[5] != _tabPhrases || _pages[6] != _tabSnippets || _pages[7] != _tabAppearance ||
                _pages[8] != _tabAbout)
            {
                return false;
            }
            int[] expectedIconIds = new[] { 0, 1, 3, 4, 2, 5, 6, 7, 8 };
            if (_toolbarIconIds.Count != expectedIconIds.Length) return false;
            for (int i = 0; i < expectedIconIds.Length; ++i)
            {
                if (_toolbarIconIds[i] != expectedIconIds[i]) return false;
            }

            // 2. Verify HK-first Module Management order (including RelaxHK, Quick 3 & Cangjie 3) & exact whole-row height
            int modItemH = Math.Max(1, _chkModules.ItemHeight);
            if (_chkModules.IntegralHeight ||
                _chkModules.Height < modItemH * 5 ||
                _moduleListIds.Count < 7 ||
                _moduleListIds[0] != "SmartCantonese" ||
                _moduleListIds[1] != "Generic-Relaxhk-cin" ||
                _moduleListIds[2] != "Generic-simplex5-hk-cin" ||
                _moduleListIds[3] != "Generic-cj5-hk-cin" ||
                _moduleListIds[4] != "Generic-simplex-cin" ||
                _moduleListIds[5] != "Generic-cj-cin" ||
                _moduleListIds[6] != "Generic-stroke5-cin")
            {
                return false;
            }

            // 3. Verify Cantonese defaults (Fuzzy & Initial Abbreviations default OFF, Shift+Letter uppercase, dynamic frequency, Space=NextPage, floating bar)
            if (_chkCantoFuzzy.Checked || _chkCantoAbbrev.Checked ||
                !_chkCantoShiftUppercase.Checked || !_chkCantoDynamicFreq.Checked ||
                _chkCantoNumericTones.Checked || !_chkShowFloatingBar.Checked ||
                SelectedComboKey(_cmbCantoSpaceMode, "") != "NextPage") return false;

            // 3b. Verify bundled Keith Li RelaxHK remark and live auto-compose default in Generic tab
            SelectPage(_tabGeneric);
            if (!SelectGenericModuleForTest("Generic-Relaxhk-cin") ||
                _lblGenericSubtitle == null ||
                _lblGenericSubtitle.Text.IndexOf("Keith Li", StringComparison.Ordinal) < 0 ||
                !_chkGenAutoCompose.Checked)
            {
                return false;
            }

            // 4. Verify Cangjie/Quick tab binds live to active generation (5代 vs 3代) independently
            SelectPage(_tabCangjieSimplex);
            SelectComboByKey(_cmbCjGeneration, "5");
            bool origSimDyn = _chkSimplexDynamicFreq.Checked;
            bool origSimSpace = _chkSimplexSpaceFirst.Checked;
            bool origCjDyn = _chkCjDynamicFreq.Checked;
            bool origGen3SimDyn = _genericDocs["Generic-simplex-cin"].GetBool("UseDynamicFrequency", false);
            _chkCjDynamicFreq.Checked = !origCjDyn;
            bool cjDidNotClobberSimplex = _genericDocs["Generic-simplex-cin"].GetBool("UseDynamicFrequency", false) == origGen3SimDyn;
            _chkCjDynamicFreq.Checked = origCjDyn;
            if (!cjDidNotClobberSimplex) return false;

            _chkSimplexDynamicFreq.Checked = !origSimDyn;
            _chkSimplexSpaceFirst.Checked = !origSimSpace;
            bool hkSynced = _genericDocs["Generic-simplex5-hk-cin"].GetBool("UseDynamicFrequency", origSimDyn) == !origSimDyn &&
                            _genericDocs["Generic-simplex5-hk-cin"].GetBool("UseSpaceAsFirstCandidateSelectionKey", origSimSpace) == !origSimSpace &&
                            _genericDocs["Generic-simplex-cin"].GetBool("UseDynamicFrequency", false) == origGen3SimDyn;
            _chkSimplexDynamicFreq.Checked = origSimDyn;
            _chkSimplexSpaceFirst.Checked = origSimSpace;
            if (!hkSynced) return false;

            // Switching to Gen 3 should not mark dirty and should independently edit Quick 3
            ClearDirty();
            SelectComboByKey(_cmbCjGeneration, "3");
            if (IsApplyEnabledForTest()) return false;
            _chkSimplexDynamicFreq.Checked = !origGen3SimDyn;
            bool gen3Synced = _genericDocs["Generic-simplex-cin"].GetBool("UseDynamicFrequency", false) == !origGen3SimDyn &&
                              _genericDocs["Generic-simplex5-hk-cin"].GetBool("UseDynamicFrequency", origSimDyn) == origSimDyn;
            _chkSimplexDynamicFreq.Checked = origGen3SimDyn;
            SelectComboByKey(_cmbCjGeneration, "5");
            if (!gen3Synced) return false;

            // 5. Verify built-in symbols populate tab 6 (when system lexicon exists) and stay read-only
            if (File.Exists(_systemDbPath))
            {
                SelectPage(_tabSnippets);
                if (_builtInCannedCategories.Count == 0 || _lstSnippetCategories.Items.Count == 0)
                {
                    return false;
                }
                int builtInIdx = -1;
                for (int i = 0; i < _lstSnippetCategories.Items.Count; ++i)
                {
                    var ce = _lstSnippetCategories.Items[i] as CannedCategoryEntry;
                    if (ce != null && ce.IsBuiltIn)
                    {
                        builtInIdx = i;
                        break;
                    }
                }
                if (builtInIdx < 0) return false;
                _lstSnippetCategories.SelectedIndex = builtInIdx;
                if (_lstSnippetItems.Items.Count == 0 || _btnSnippetRemCat.Enabled || _btnSnippetAddItem.Enabled)
                {
                    return false;
                }

                // 6. Verify Yale scheme-aware Phrase Editor round-trip ("真係" -> "jan hai" -> stored as "粵:zan,hai")
                //    AND that switching Cantonese scheme refreshes untouched auto-filled readings cleanly.
                SelectPage(_tabPhrases);
                SelectComboByKey(_cmbCantoScheme, "Yale");
                SelectComboByKey(_cmbPhraseReadingMode, "Cantonese");
                _userEditedReading = false;
                _txtNewPhrase.Text = "\u771F\u4FC2"; // 真係
                string yaleAuto = (_txtNewReading.Text ?? string.Empty).Trim();
                if (!string.Equals(yaleAuto, "jan hai", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
                SelectComboByKey(_cmbCantoScheme, "Jyutping");
                string jpAuto = (_txtNewReading.Text ?? string.Empty).Trim();
                if (!string.Equals(jpAuto, "zan hai", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
                SelectComboByKey(_cmbCantoScheme, "Yale");
                if (!string.Equals((_txtNewReading.Text ?? string.Empty).Trim(), "jan hai", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
                AddUserPhrase();
                bool storedCanonicalZanHai = false;
                for (int r = 0; r < _phraseGrid.Rows.Count; ++r)
                {
                    if (string.Equals(Convert.ToString(_phraseGrid.Rows[r].Cells[0].Value), "\u771F\u4FC2", StringComparison.Ordinal))
                    {
                        var key = _phraseGrid.Rows[r].Tag as PhraseRowKey;
                        storedCanonicalZanHai = (key != null && string.Equals(key.Reading, "\u7CB5:zan,hai", StringComparison.Ordinal));
                        _phraseGrid.ClearSelection();
                        _phraseGrid.Rows[r].Selected = true;
                        DeleteSelectedPhrase();
                        break;
                    }
                }
                if (!storedCanonicalZanHai) return false;

                // 6b. Wave 2B C-M10: Verify CreateEditPhraseDialog displays Yale ("jan", "hai") for "真係" ("粵:zan,hai"),
                //     saves without corrupting Yale `jan` into Jyutping `jan`, and handles "粵簡:" / "粵調:" cleanly.
                if (PhraseNative.KeyKeyPhrase_AddOrUpdate(_userPhraseDbPath, "\u771F\u4FC2", "yale:jan,hai") == 0)
                    return false;
                Func<Control, List<ComboBox>> collectCombos = null;
                collectCombos = (rootCtrl) =>
                {
                    var found = new List<ComboBox>();
                    foreach (Control child in rootCtrl.Controls)
                    {
                        var cb = child as ComboBox;
                        if (cb != null) found.Add(cb);
                        if (child.HasChildren) found.AddRange(collectCombos(child));
                    }
                    return found;
                };
                using (Form editYaleDlg = CreateEditPhraseDialog(new PhraseRowKey("\u771F\u4FC2", "\u7CB5:zan,hai")))
                {
                    try
                    {
                        WinFormsDpiHelper.PrepareOffScreenForLayoutTest(editYaleDlg);
                        List<ComboBox> cbs = collectCombos(editYaleDlg);
                        if (cbs.Count != 2 ||
                            !string.Equals(cbs[0].Text, "jan", StringComparison.Ordinal) ||
                            !string.Equals(cbs[1].Text, "hai", StringComparison.Ordinal) ||
                            !cbs[0].Items.Contains("jan"))
                        {
                            return false;
                        }
                        var saveBtn = editYaleDlg.AcceptButton as Button;
                        if (saveBtn == null) return false;
                        saveBtn.PerformClick();
                        if (editYaleDlg.DialogResult != DialogResult.OK) return false;
                    }
                    finally
                    {
                        editYaleDlg.Hide();
                    }
                }
                RefreshPhraseGrid();
                bool editPreservedZanHai = false;
                for (int r = 0; r < _phraseGrid.Rows.Count; ++r)
                {
                    if (string.Equals(Convert.ToString(_phraseGrid.Rows[r].Cells[0].Value), "\u771F\u4FC2", StringComparison.Ordinal))
                    {
                        var key = _phraseGrid.Rows[r].Tag as PhraseRowKey;
                        editPreservedZanHai = (key != null && string.Equals(key.Reading, "\u7CB5:zan,hai", StringComparison.Ordinal));
                        break;
                    }
                }
                PhraseNative.KeyKeyPhrase_DeletePhrase(_userPhraseDbPath, "\u771F\u4FC2", "\u7CB5:zan,hai");
                if (!editPreservedZanHai) return false;

                // Verify "粵簡:" (abbreviation) and "粵調:" (toned) edit round-trip without misclassifying as Bopomofo
                if (PhraseNative.KeyKeyPhrase_AddOrUpdate(_userPhraseDbPath, "\u5514\u8A72\u6652", "\u7CB5\u7C21:mgs") == 0)
                    return false;
                using (Form editAbbrevDlg = CreateEditPhraseDialog(new PhraseRowKey("\u5514\u8A72\u6652", "\u7CB5\u7C21:mgs")))
                {
                    try
                    {
                        WinFormsDpiHelper.PrepareOffScreenForLayoutTest(editAbbrevDlg);
                        List<ComboBox> cbs = collectCombos(editAbbrevDlg);
                        var saveBtn = editAbbrevDlg.AcceptButton as Button;
                        if (cbs.Count != 1 || cbs[0].Text != "mgs" || saveBtn == null) return false;
                        saveBtn.PerformClick();
                        if (editAbbrevDlg.DialogResult != DialogResult.OK) return false;
                    }
                    finally
                    {
                        editAbbrevDlg.Hide();
                    }
                }
                RefreshPhraseGrid();
                bool editPreservedAbbrev = false;
                for (int r = 0; r < _phraseGrid.Rows.Count; ++r)
                {
                    if (string.Equals(Convert.ToString(_phraseGrid.Rows[r].Cells[0].Value), "\u5514\u8A72\u6652", StringComparison.Ordinal))
                    {
                        var key = _phraseGrid.Rows[r].Tag as PhraseRowKey;
                        editPreservedAbbrev = (key != null && string.Equals(key.Reading, "\u7CB5\u7C21:mgs", StringComparison.Ordinal));
                        break;
                    }
                }
                PhraseNative.KeyKeyPhrase_DeletePhrase(_userPhraseDbPath, "\u5514\u8A72\u6652", "\u7CB5\u7C21:mgs");
                if (!editPreservedAbbrev) return false;

                if (PhraseNative.KeyKeyPhrase_AddOrUpdate(_userPhraseDbPath, "\u65E5", "\u7CB5\u8ABF:jat6") == 0)
                    return false;
                using (Form editTonedDlg = CreateEditPhraseDialog(new PhraseRowKey("\u65E5", "\u7CB5\u8ABF:jat6")))
                {
                    try
                    {
                        WinFormsDpiHelper.PrepareOffScreenForLayoutTest(editTonedDlg);
                        List<ComboBox> cbs = collectCombos(editTonedDlg);
                        var saveBtn = editTonedDlg.AcceptButton as Button;
                        if (cbs.Count != 1 || cbs[0].Text != "jat6" || saveBtn == null) return false;
                        saveBtn.PerformClick();
                        if (editTonedDlg.DialogResult != DialogResult.OK) return false;
                    }
                    finally
                    {
                        editTonedDlg.Hide();
                    }
                }
                RefreshPhraseGrid();
                bool editPreservedToned = false;
                for (int r = 0; r < _phraseGrid.Rows.Count; ++r)
                {
                    if (string.Equals(Convert.ToString(_phraseGrid.Rows[r].Cells[0].Value), "\u65E5", StringComparison.Ordinal))
                    {
                        var key = _phraseGrid.Rows[r].Tag as PhraseRowKey;
                        editPreservedToned = (key != null && string.Equals(key.Reading, "\u7CB5\u8ABF:jat6", StringComparison.Ordinal));
                        break;
                    }
                }
                PhraseNative.KeyKeyPhrase_DeletePhrase(_userPhraseDbPath, "\u65E5", "\u7CB5\u8ABF:jat6");
                if (!editPreservedToned) return false;
                RefreshPhraseGrid();
            }

            // 7. Wave 3 C-m7: Last-module uncheck rejection must NOT mark dirty, and custom
            //    CandidateSelectionKeys must survive PopulateControls() without resetting to preset 0.
            var savedChecks = new bool[_chkModules.Items.Count];
            for (int i = 0; i < _chkModules.Items.Count; ++i)
            {
                savedChecks[i] = _chkModules.GetItemChecked(i);
            }
            for (int i = 1; i < _chkModules.Items.Count; ++i)
            {
                if (_chkModules.GetItemChecked(i)) _chkModules.SetItemChecked(i, false);
            }
            if (!_chkModules.GetItemChecked(0)) _chkModules.SetItemChecked(0, true);
            ClearDirty();
            _chkModules.SetItemChecked(0, false);
            bool lastModuleGuardClean = _chkModules.GetItemChecked(0) && !IsApplyEnabledForTest();
            for (int i = 0; i < savedChecks.Length; ++i)
            {
                if (_chkModules.GetItemChecked(i) != savedChecks[i]) _chkModules.SetItemChecked(i, savedChecks[i]);
            }
            ClearDirty();
            if (!lastModuleGuardClean) return false;

            string origCantoSelKeys = _cantoneseDoc.GetString("CandidateSelectionKeys", "1234567890");
            string origSmartSelKeys = _smartDoc.GetString("CandidateSelectionKeys", "123456789");
            _cantoneseDoc.SetString("CandidateSelectionKeys", "qwertasdf");
            _smartDoc.SetString("CandidateSelectionKeys", "12345");
            _suppressDirty = true;
            try
            {
                PopulateControls();
            }
            finally
            {
                _suppressDirty = false;
            }
            bool customSelKeysPreserved =
                string.Equals(Convert.ToString(_cmbCantoSelKeys.SelectedItem), "qwertasdf", StringComparison.Ordinal) &&
                string.Equals(Convert.ToString(_cmbSelKeys.SelectedItem), "12345", StringComparison.Ordinal);
            _cantoneseDoc.SetString("CandidateSelectionKeys", origCantoSelKeys);
            _smartDoc.SetString("CandidateSelectionKeys", origSmartSelKeys);
            _cmbCantoSelKeys.Items.Remove("qwertasdf");
            _cmbSelKeys.Items.Remove("12345");
            _suppressDirty = true;
            try
            {
                PopulateControls();
            }
            finally
            {
                _suppressDirty = false;
            }
            if (!customSelKeysPreserved) return false;

            // 8. Wave 3 C-m7 & C-m8: Disk-committed .cin import via IPC/drag-drop must preserve clean
            //    dirty state (Apply stays disabled) and unsuppress mixed-case prior ModulesSuppressedFromUI entries.
            string tempCinSrc = Path.Combine(Path.GetTempPath(), "HKTestCase.cin");
            try
            {
                File.WriteAllText(
                    tempCinSrc,
                    "%gen_inp\r\n%ename HKTestCase\r\n%cname 測試表\r\n%selkey 123456789\r\n%keyname begin\r\na 日\r\n%keyname end\r\n%chardef begin\r\na 日\r\n%chardef end\r\n",
                    new UTF8Encoding(false));
                string expectedCinId = CinHelper.ModuleIdFromFileName("HKTestCase.cin");
                string generalPathForCin = PlistStore.PathForModule(_userDir);
                PlistDocument origGeneralDoc = PlistStore.Load(generalPathForCin);
                List<string> origSup = origGeneralDoc.GetArray("ModulesSuppressedFromUI");
                List<string> seededSup = new List<string>(origSup);
                seededSup.Add(expectedCinId.ToUpperInvariant());
                origGeneralDoc.SetArray("ModulesSuppressedFromUI", seededSup);
                PlistStore.SaveAtomic(generalPathForCin, origGeneralDoc);
                _generalDoc = PlistStore.Load(generalPathForCin);

                ClearDirty();
                HandleIpcCommand("IMPORT_CIN:" + tempCinSrc);
                bool ipcCleanApply = !IsApplyEnabledForTest();
                bool cinInstalledAndChecked = false;
                for (int i = 0; i < _chkModules.Items.Count; ++i)
                {
                    var modItem = _chkModules.Items[i] as ModuleListItem;
                    if (modItem != null && string.Equals(modItem.Id, expectedCinId, StringComparison.OrdinalIgnoreCase))
                    {
                        cinInstalledAndChecked = _chkModules.GetItemChecked(i);
                        break;
                    }
                }
                List<string> afterImportSup = PlistStore.Load(generalPathForCin).GetArray("ModulesSuppressedFromUI");
                bool unsuppressedCaseInsensitive = !afterImportSup.Exists(
                    x => string.Equals(x, expectedCinId, StringComparison.OrdinalIgnoreCase));

                // Clean removal must keep Apply disabled; pre-existing dirty state must remain enabled.
                ClearDirty();
                CinHelper.RemoveInstalledCin(_userDir, expectedCinId);
                _genericDocs.Remove(expectedCinId);
                ApplyCinInventoryRefreshPreservingDirty(null, null, false, false);
                bool removeCleanApply = !IsApplyEnabledForTest();

                origGeneralDoc.SetArray("ModulesSuppressedFromUI", origSup);
                PlistStore.SaveAtomic(generalPathForCin, origGeneralDoc);
                _generalDoc = PlistStore.Load(generalPathForCin);
                RefreshAfterCinInventoryChanged(null);
                SelectPage(_tabGeneral);

                if (!ipcCleanApply || !cinInstalledAndChecked || !unsuppressedCaseInsensitive || !removeCleanApply)
                {
                    return false;
                }
            }
            finally
            {
                try { if (File.Exists(tempCinSrc)) File.Delete(tempCinSrc); } catch { }
            }

            ClearDirty();
            return true;
        }

        public bool IsAboutTabSelectedForTest()
        {
            return _activePage == _tabAbout;
        }

        public void TriggerIpcForTest(string cmd)
        {
            if (!IsHandleCreated)
            {
                IntPtr unused = Handle;
            }
            HandleIpcCommand(cmd);
        }

        public void SetSimulatedUpdateAvailableForTest(string version, string releaseUrl)
        {
            ApplyUpdateAvailableUi(new UpdateCheckResult
            {
                Status = UpdateCheckStatus.UpdateAvailable,
                CurrentVersion = UpdateChecker.GetCurrentVersion(),
                LatestVersion = version,
                ReleasePageUrl = releaseUrl,
                SetupAssetName = "KeyKeyWin-Setup-" + version + ".exe",
                SetupDownloadUrl = "https://github.com/keithligh/KeyKeyWin/releases/download/v" + version + "/KeyKeyWin-Setup-" + version + ".exe",
                SetupAssetSize = 14 * 1024 * 1024,
                Sha256SumsDownloadUrl = "https://github.com/keithligh/KeyKeyWin/releases/download/v" + version + "/SHA256SUMS.txt"
            });
        }

        public void ResetUpdateUiForTest()
        {
            AbortAndDetachUpdateOperation();
            ApplyUpdateIdleUi();
        }

        public bool TestCancelDownloadPreservesPendingReleaseForTest()
        {
            var tcs = new TaskCompletionSource<VerifiedInstallerResult>();
            bool tokenRegisteredAfterCancelCheck = false;
            try
            {
                WinFormsDpiHelper.PrepareOffScreenForLayoutTest(this);
                SelectPage(_tabAbout);
                SetSimulatedUpdateAvailableForTest("1.0.7", "https://github.com/keithligh/KeyKeyWin/releases/tag/v1.0.7");

                _updateDownloadOverrideForTest = (info, prog, ct) =>
                {
                    CancellationTokenRegistration reg = ct.Register(() =>
                    {
                        // Verify registering a second callback on ct during cancellation does not throw ObjectDisposedException
                        using (ct.Register(() => { }))
                        {
                            tokenRegisteredAfterCancelCheck = true;
                        }
                        tcs.TrySetCanceled();
                    });
                    tcs.Task.ContinueWith(_ => reg.Dispose());
                    return tcs.Task;
                };

                Task downloadTask = BeginDownloadAndUpgradeCoreAsync();
                Application.DoEvents();
                if (!_updateBusy || _btnCheckUpdate == null || !_btnCheckUpdate.Enabled)
                {
                    return false;
                }

                // Trigger Cancel Download via the real button click handler
                _btnCheckUpdate.PerformClick();
                var sw = Stopwatch.StartNew();
                while (!downloadTask.IsCompleted && sw.ElapsedMilliseconds < 3000)
                {
                    Application.DoEvents();
                    System.Threading.Thread.Sleep(5);
                }

                return downloadTask.IsCompleted &&
                       !downloadTask.IsFaulted &&
                       tokenRegisteredAfterCancelCheck &&
                       !_updateBusy &&
                       _pendingUpdate != null &&
                       string.Equals(_pendingUpdate.LatestVersion, "1.0.7", StringComparison.Ordinal) &&
                       _btnInstallUpdate != null && _btnInstallUpdate.Visible && _btnInstallUpdate.Enabled &&
                       _btnCheckUpdate != null && _btnCheckUpdate.Enabled &&
                       _prgUpdate != null && !_prgUpdate.Visible;
            }
            finally
            {
                _updateDownloadOverrideForTest = null;
                tcs.TrySetCanceled();
                ResetUpdateUiForTest();
                Hide();
            }
        }

        public bool TestLaunchFailureShowsDistinctMessageForTest()
        {
            try
            {
                WinFormsDpiHelper.PrepareOffScreenForLayoutTest(this);
                SelectPage(_tabAbout);
                SetSimulatedUpdateAvailableForTest("1.0.7", "https://github.com/keithligh/KeyKeyWin/releases/tag/v1.0.7");
                string missingExe = Path.Combine(Path.GetTempPath(), "keykey-missing-" + Guid.NewGuid().ToString("N") + ".exe");

                _updateDownloadOverrideForTest = (info, prog, ct) => Task.FromResult(new VerifiedInstallerResult
                {
                    InstallerPath = missingExe,
                    StageDirectory = Path.GetTempPath(),
                    VerifiedSha256Hex = new string('a', 64),
                    FileBytes = 4096
                });

                Task downloadTask = BeginDownloadAndUpgradeCoreAsync();
                var sw = Stopwatch.StartNew();
                while (!downloadTask.IsCompleted && sw.ElapsedMilliseconds < 3000)
                {
                    Application.DoEvents();
                    System.Threading.Thread.Sleep(5);
                }

                string status = _lblUpdateStatus != null ? (_lblUpdateStatus.Text ?? "") : "";
                bool hasLaunchMsg = status.IndexOf("無法自動啟動", StringComparison.Ordinal) >= 0 ||
                                    status.IndexOf("无法自动启动", StringComparison.Ordinal) >= 0 ||
                                    status.IndexOf("could not be launched", StringComparison.OrdinalIgnoreCase) >= 0;
                bool hasFalseDownloadErr = status.IndexOf("下載或 SHA-256 驗證失敗", StringComparison.Ordinal) >= 0 ||
                                           status.IndexOf("下载或 SHA-256 验证失败", StringComparison.Ordinal) >= 0 ||
                                           status.IndexOf("Download or SHA-256 verification failed", StringComparison.OrdinalIgnoreCase) >= 0;

                return downloadTask.IsCompleted &&
                       !downloadTask.IsFaulted &&
                       !_updateBusy &&
                       hasLaunchMsg &&
                       !hasFalseDownloadErr &&
                       _btnInstallUpdate != null && _btnInstallUpdate.Enabled &&
                       _btnCheckUpdate != null && _btnCheckUpdate.Enabled;
            }
            finally
            {
                _updateDownloadOverrideForTest = null;
                ResetUpdateUiForTest();
                Hide();
            }
        }

        public bool TestAuthorCreditLinksForTest()
        {
            if (_cmbUiLang == null || _cmbUiLang.Items.Count < 1 ||
                !(_cmbUiLang.Items[0] is KeyValuePair<string, string>) ||
                !string.Equals(((KeyValuePair<string, string>)_cmbUiLang.Items[0]).Key, "zh-HK", StringComparison.Ordinal) ||
                !string.Equals(((KeyValuePair<string, string>)_cmbUiLang.Items[0]).Value, "繁體中文", StringComparison.Ordinal))
            {
                return false;
            }
            return _lnkAuthorCredit != null &&
                   _lnkAuthorCredit.Text.IndexOf("Keith Li", StringComparison.Ordinal) >= 0 &&
                   _lnkAuthorCredit.Text.IndexOf("linkedin.com", StringComparison.OrdinalIgnoreCase) < 0 &&
                   _lnkAuthorCredit.Links.Count == 2 &&
                   string.Equals(_lnkAuthorCredit.Text.Substring(_lnkAuthorCredit.Links[0].Start, _lnkAuthorCredit.Links[0].Length), "LinkedIn", StringComparison.Ordinal) &&
                   string.Equals(_lnkAuthorCredit.Links[0].LinkData as string, "https://www.linkedin.com/in/keithlihk/", StringComparison.Ordinal) &&
                   string.Equals(_lnkAuthorCredit.Text.Substring(_lnkAuthorCredit.Links[1].Start, _lnkAuthorCredit.Links[1].Length), "keithli.com", StringComparison.Ordinal) &&
                   string.Equals(_lnkAuthorCredit.Links[1].LinkData as string, "https://keithli.com/", StringComparison.Ordinal);
        }

        public void VerifyAllTabsAndDialogsLayoutForTest()
        {
            Action<string> verifyAllViews = (variantTag) =>
            {
                string scaleStr = _dpiScale.ToString("0.00", CultureInfo.InvariantCulture);
                using (Font tabFont = WinFormsDpiHelper.CreateFont("Microsoft JhengHei UI", 8.5f, _dpiScale, FontStyle.Bold))
                {
                    for (int i = 0; i < _toolbarButtons.Count; ++i)
                    {
                        ToolbarTabButton tb = _toolbarButtons[i];
                        Size lblSz = TextRenderer.MeasureText(tb.Text, tabFont, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                        if (tb.ClientSize.Width + 2 < lblSz.Width + S(6))
                        {
                            throw new Exception("Toolbar tab '" + tb.Text + "' truncated at Preferences[" + _lang + "," + variantTag + ",scale=" + scaleStr + "]: width=" + tb.ClientSize.Width + ", labelW=" + lblSz.Width);
                        }
                        if (tb.ClientSize.Height < S(16) + lblSz.Height + S(8))
                        {
                            throw new Exception("Toolbar tab '" + tb.Text + "' too short at Preferences[" + _lang + "," + variantTag + ",scale=" + scaleStr + "]: height=" + tb.ClientSize.Height);
                        }
                    }
                }

                for (int p = 0; p < _pages.Count; ++p)
                {
                    SelectPageByIndexForTest(p);
                    PerformLayout();
                    Application.DoEvents();
                    WinFormsDpiHelper.VerifyNoClippedControls(
                        this,
                        "PreferencesForm[" + _lang + "," + variantTag + ",tab=" + p + ",scale=" + scaleStr + "]",
                        _dpiScale);
                    if (p == 5 && _phraseGrid != null && _phraseGrid.RowTemplate != null)
                    {
                        int expectedRowH = Math.Max(24, S(28));
                        if (_phraseGrid.RowTemplate.Height != expectedRowH)
                        {
                            throw new Exception("Phrase grid RowTemplate.Height mismatch at Preferences[" + _lang + "," + variantTag + ",scale=" + scaleStr + "]: got " + _phraseGrid.RowTemplate.Height + ", expected " + expectedRowH);
                        }
                        for (int r = 0; r < _phraseGrid.Rows.Count; ++r)
                        {
                            if (!_phraseGrid.Rows[r].IsNewRow && _phraseGrid.Rows[r].Height != expectedRowH)
                            {
                                throw new Exception("Phrase grid row[" + r + "].Height mismatch at Preferences[" + _lang + "," + variantTag + ",scale=" + scaleStr + "]: got " + _phraseGrid.Rows[r].Height + ", expected " + expectedRowH);
                            }
                        }
                    }
                }

                // Also verify Tab 8 (About) zero-clip layout when Update Available buttons + longer status text are active
                SelectPage(_tabAbout);
                SetSimulatedUpdateAvailableForTest("1.0.7", "https://github.com/keithligh/KeyKeyWin/releases/tag/v1.0.7");
                PerformLayout();
                Application.DoEvents();
                WinFormsDpiHelper.VerifyNoClippedControls(
                    this,
                    "PreferencesForm[" + _lang + "," + variantTag + ",tab=8-updateAvailable,scale=" + scaleStr + "]",
                    _dpiScale);
                ResetUpdateUiForTest();
            };

            bool seededLayoutPhrase = false;
            const string layoutProbePhrase = "\u5514\u8A72\u6652";
            const string layoutProbeReading = "\u7CB5:m,goi,saai";
            try
            {
                if (PhraseNative.KeyKeyPhrase_GetCount(_userPhraseDbPath) == 0 &&
                    PhraseNative.KeyKeyPhrase_AddOrUpdate(_userPhraseDbPath, layoutProbePhrase, layoutProbeReading) != 0)
                {
                    seededLayoutPhrase = true;
                    if (_phraseGridLoaded)
                    {
                        RefreshPhraseGrid();
                    }
                }
                WinFormsDpiHelper.PrepareOffScreenForLayoutTest(this);
                string curVer = UpdateChecker.GetCurrentVersion();
                if (string.IsNullOrEmpty(Text) || Text.IndexOf(curVer, StringComparison.Ordinal) < 0)
                {
                    throw new Exception("PreferencesForm title missing current version '" + curVer + "' at lang=" + _lang + ": got '" + Text + "'");
                }
                Size defaultSize = Size;
                if (_testDpiScale.HasValue)
                {
                    Size expectedDefault = SSize(880, 690);
                    Size expectedMin = SSize(840, 620);
                    if (Size != expectedDefault || MinimumSize != expectedMin)
                    {
                        throw new Exception("Simulated DPI canvas clamped at scale=" + _dpiScale.ToString("0.00", CultureInfo.InvariantCulture) + ": size=" + Size + " (expected " + expectedDefault + "), min=" + MinimumSize + " (expected " + expectedMin + ")");
                    }
                }
                verifyAllViews("default");

                // Exercise MinimumSize (840x620 DIPs) to guarantee zero clipping when user shrinks window
                Size = MinimumSize;
                PerformLayout();
                Application.DoEvents();
                verifyAllViews("minSize");
                Size = defaultSize;
                PerformLayout();
                Application.DoEvents();

                // Exercise live Per-Monitor DPI rescale round-trip (1.0x -> 1.5x -> 1.0x)
                if (_testDpiScale.HasValue && Math.Abs(_testDpiScale.Value - 1.0f) < 0.01f)
                {
                    WinFormsDpiHelper.RescaleFormForTest(this, 1.0f, 1.5f, ref _dpiScale, _fonts, 840, 620, () =>
                    {
                        RefreshDpiBitmaps();
                        FitAllComboBoxes();
                        FitModuleListExactRows();
                        if (_previewPanel != null) _previewPanel.Invalidate();
                    });
                    Application.DoEvents();
                    verifyAllViews("dpiRescale150");
                    if (_phraseGrid != null)
                    {
                        SelectPageByIndexForTest(5);
                        PerformLayout();
                        Application.DoEvents();
                        if (_phraseGrid.ColumnHeadersDefaultCellStyle.Font == null ||
                            _phraseGrid.ColumnHeadersDefaultCellStyle.Font.Height <= 0)
                        {
                            throw new Exception("Phrase grid header font invalid after 1.0x->1.5x DPI rescale.");
                        }
                        using (var gridBmp = new Bitmap(Math.Max(1, _phraseGrid.Width), Math.Max(1, _phraseGrid.Height)))
                        {
                            _phraseGrid.DrawToBitmap(gridBmp, new Rectangle(0, 0, gridBmp.Width, gridBmp.Height));
                            int usedH = _phraseGrid.ColumnHeadersHeight + (_phraseGrid.Rows.Count * Math.Max(24, S(28)));
                            if (gridBmp.Width > 16 && gridBmp.Height > usedH + 24)
                            {
                                Color bottomPx = gridBmp.GetPixel(gridBmp.Width / 2, gridBmp.Height - 6);
                                if (bottomPx.R < 250 || bottomPx.G < 250 || bottomPx.B < 250)
                                {
                                    throw new Exception("Phrase grid bottom viewport unpainted after DPI rescale (RGB=" + bottomPx.R + "," + bottomPx.G + "," + bottomPx.B + ").");
                                }
                            }
                        }
                    }

                    // Simulate 1024x768 monitor WM_GETMINMAXINFO clamping (SM_CXMAXTRACK = 1036px) at 1.5x DPI
                    // so multi-line GroupBox wrapping regressions are caught locally as well as on headless CI runners.
                    Size rescaledSize = Size;
                    MinimumSize = Size.Empty;
                    Size = new Size(Math.Min(rescaledSize.Width, 1036), Math.Min(rescaledSize.Height, 768));
                    PerformLayout();
                    Application.DoEvents();
                    verifyAllViews("dpiRescale150_compact1024");
                    Size = rescaledSize;
                    MinimumSize = WinFormsDpiHelper.ScaleSize(840, 620, _dpiScale);
                    PerformLayout();
                    Application.DoEvents();

                    WinFormsDpiHelper.RescaleFormForTest(this, 1.5f, 1.0f, ref _dpiScale, _fonts, 840, 620, () =>
                    {
                        RefreshDpiBitmaps();
                        FitAllComboBoxes();
                        FitModuleListExactRows();
                        if (_previewPanel != null) _previewPanel.Invalidate();
                    });
                    Application.DoEvents();
                    verifyAllViews("dpiRoundTrip100");
                    if (_phraseGrid != null)
                    {
                        SelectPageByIndexForTest(5);
                        PerformLayout();
                        Application.DoEvents();
                        using (var gridBmp = new Bitmap(Math.Max(1, _phraseGrid.Width), Math.Max(1, _phraseGrid.Height)))
                        {
                            _phraseGrid.DrawToBitmap(gridBmp, new Rectangle(0, 0, gridBmp.Width, gridBmp.Height));
                            int usedH = _phraseGrid.ColumnHeadersHeight + (_phraseGrid.Rows.Count * Math.Max(24, S(28)));
                            if (gridBmp.Width > 16 && gridBmp.Height > usedH + 24)
                            {
                                Color bottomPx = gridBmp.GetPixel(gridBmp.Width / 2, gridBmp.Height - 6);
                                if (bottomPx.R < 250 || bottomPx.G < 250 || bottomPx.B < 250)
                                {
                                    throw new Exception("Phrase grid bottom viewport unpainted after DPI rescale (RGB=" + bottomPx.R + "," + bottomPx.G + "," + bottomPx.B + ").");
                                }
                            }
                        }
                    }
                }

                WinFormsDpiHelper.DpiFontBag exclFonts;
                using (Form exclDlg = CreateExcludedPhrasesDialog(out exclFonts))
                {
                    string scaleStr = _dpiScale.ToString("0.00", CultureInfo.InvariantCulture);
                    try
                    {
                        WinFormsDpiHelper.PrepareOffScreenForLayoutTest(exclDlg);
                        WinFormsDpiHelper.VerifyNoClippedControls(
                            exclDlg,
                            "ExcludedPhrasesDialog[" + _lang + ",default,scale=" + scaleStr + "]",
                            _dpiScale);

                        exclDlg.Size = exclDlg.MinimumSize;
                        exclDlg.PerformLayout();
                        Application.DoEvents();
                        WinFormsDpiHelper.VerifyNoClippedControls(
                            exclDlg,
                            "ExcludedPhrasesDialog[" + _lang + ",minSize,scale=" + scaleStr + "]",
                            _dpiScale);

                        if (_testDpiScale.HasValue && Math.Abs(_testDpiScale.Value - 1.0f) < 0.01f)
                        {
                            float exclScale = 1.0f;
                            WinFormsDpiHelper.RescaleFormForTest(exclDlg, 1.0f, 1.5f, ref exclScale, exclFonts, 460, 320, null);
                            Application.DoEvents();
                            using (var dlgBmp = new Bitmap(Math.Max(1, exclDlg.Width), Math.Max(1, exclDlg.Height)))
                            {
                                exclDlg.DrawToBitmap(dlgBmp, new Rectangle(0, 0, dlgBmp.Width, dlgBmp.Height));
                            }
                            WinFormsDpiHelper.VerifyNoClippedControls(
                                exclDlg,
                                "ExcludedPhrasesDialog[" + _lang + ",dpiRescale150,scale=1.50]",
                                exclScale);

                            WinFormsDpiHelper.RescaleFormForTest(exclDlg, 1.5f, 1.0f, ref exclScale, exclFonts, 460, 320, null);
                            Application.DoEvents();
                            using (var dlgBmp = new Bitmap(Math.Max(1, exclDlg.Width), Math.Max(1, exclDlg.Height)))
                            {
                                exclDlg.DrawToBitmap(dlgBmp, new Rectangle(0, 0, dlgBmp.Width, dlgBmp.Height));
                            }
                        }
                    }
                    finally
                    {
                        exclDlg.Hide();
                    }
                }

                using (Form editDlg = CreateEditPhraseDialog(new PhraseRowKey("\u771F\u4FC2", "\u7CB5:zan,hai")))
                {
                    string scaleStr = _dpiScale.ToString("0.00", CultureInfo.InvariantCulture);
                    try
                    {
                        WinFormsDpiHelper.PrepareOffScreenForLayoutTest(editDlg);
                        WinFormsDpiHelper.VerifyNoClippedControls(
                            editDlg,
                            "EditPhraseDialog[" + _lang + ",default,scale=" + scaleStr + "]",
                            _dpiScale);

                        editDlg.Size = editDlg.MinimumSize;
                        editDlg.PerformLayout();
                        Application.DoEvents();
                        WinFormsDpiHelper.VerifyNoClippedControls(
                            editDlg,
                            "EditPhraseDialog[" + _lang + ",minSize,scale=" + scaleStr + "]",
                            _dpiScale);
                    }
                    finally
                    {
                        editDlg.Hide();
                    }
                }
            }
            finally
            {
                if (seededLayoutPhrase)
                {
                    PhraseNative.KeyKeyPhrase_DeletePhrase(_userPhraseDbPath, layoutProbePhrase, layoutProbeReading);
                    if (_phraseGridLoaded)
                    {
                        RefreshPhraseGrid();
                    }
                }
                Hide();
            }
        }
    }
}
