using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class Configurator
{
    internal static readonly int ActivateWindow = RegisterWindowMessage("AKP05E-Pro.Bindings.Activate");
    [STAThread]
    private static void Main(string[] args)
    {
        if (GitHubUpdates.TryInstall(args)) return;
        bool launchedAtSignIn = args.Contains(WindowsStartup.Argument, StringComparer.OrdinalIgnoreCase);
        SetProcessDPIAware();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        bool first;
        using (var instance = new System.Threading.Mutex(true, @"Local\AKP05E-Pro-Bindings", out first))
        {
            if (!first)
            {
                if (!launchedAtSignIn && ActivateWindow != 0) PostMessage(new IntPtr(0xffff), ActivateWindow, IntPtr.Zero, IntPtr.Zero);
                return;
            }
            try
            {
                using (var window = new BindingsWindow(AppDomain.CurrentDomain.BaseDirectory))
                using (var context = new ApplicationContext())
                {
                    if (launchedAtSignIn && !window.StartsWithWindows) return;
                    window.FormClosed += delegate { context.ExitThread(); };
                    window.StartInTray(launchedAtSignIn);
                    Application.Run(context);
                }
            }
            catch (Exception e) { MessageBox.Show(e.Message, "AKP05E Pro", MessageBoxButtons.OK, MessageBoxIcon.Error); }
            finally { instance.ReleaseMutex(); }
        }
    }
    [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int RegisterWindowMessage(string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool PostMessage(IntPtr window, int message, IntPtr wparam, IntPtr lparam);
}

internal sealed class BindingsWindow : Form
{
    private const int EditorWidth = 626;
    private static readonly Font Heading = new Font("Segoe UI", 18, FontStyle.Bold);
    private static readonly Font Small = new Font("Segoe UI", 9);
    internal static readonly Font Body = new Font("Segoe UI", 10);
    private static readonly string[] Directions = { "左回転", "押下", "右回転" };
    private static readonly string[] MediaCodes = { "VOLUME_DOWN", "VOLUME_UP", "MUTE", "PLAY_PAUSE", "PREV_TRACK", "NEXT_TRACK" };
    private static readonly string[] MediaNames = { "音量を下げる", "音量を上げる", "ミュート", "再生 / 一時停止", "前の曲", "次の曲" };
    private static readonly string[] Names = {
        "未割り当て", "キー", "キーコンビネーション", "メディア操作", "ソフトウェア起動",
        "フォルダーを開く", "ファイルを開く", "プロファイル切替", "ページ切替", "音声出力切替",
        "", "", "OBS リプレイ保存", "OBS スクリーンショット",
        "アプリ別音量調節", "Windows音量", "Spotify音量（アプリ内）", "Discord マイク（RPC）", "Discord スピーカー（RPC）", "URLを開く"
    };

    private readonly string file;
    private readonly Workspace state;
    private readonly SpotifyClient spotify;
    private readonly DiscordClient discord;
    private readonly CheckBox showCaption;
    private ShellApps.Entry pickedApp;
    private readonly ToolTip tips = new ToolTip();
    private readonly ScopeList profiles, pages;
    private readonly Choice target, targetSecond, meterMode;
    private readonly Tile[] profileOrder = new Tile[2], pageOrder = new Tile[2];
    private readonly ActionLibrary action;
    private readonly Label status, selectedName, actionLabel, targetLabel, targetSecondLabel, stepLabel, error, imageLabel;
    private readonly Surface editor, turnPanel, valuePanel, stepPanel;
    private readonly TextBox value, step;
    private readonly Tile start, save, clear, browse, sampleButton, imageButton, removeImage;
    private readonly Tile[] directions = new Tile[3];
    private readonly BindButton[] keys = new BindButton[10], taps = new BindButton[4], knobs = new BindButton[4];
    private List<string> targetValues = new List<string>();
    private ActionKind[] available;
    private Icon windowIcon;
    private NotifyIcon tray;
    private ContextMenuStrip trayMenu;

    private volatile DeckSnapshot snapshot;
    private DeckSession session;
    private string lastError;
    private int group, control, turn = 1;
    private bool loading, dirty, recording, confirming, closing, stopping;
    private bool selectionDirty;
    private bool exitRequested;
    private bool restoring;
    private ButtonDrag activeDrag;
    internal bool StartsWithWindows { get { return state.Settings.StartWithWindows ?? true; } }

    internal BindingsWindow(string directory)
    {
        file = Path.Combine(directory, "profiles.json");
        state = Workspace.Load(file, Path.Combine(directory, "bindings.txt"));
        spotify = new SpotifyClient(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                                 "AKP05E-Pro","Spotify"));
        discord = new DiscordClient(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                                 "AKP05E-Pro","Discord"));
        snapshot = new DeckSnapshot(state);
        Text = "AKP05E Pro";
        Font = Body;
        BackColor = Palette.Background;
        ForeColor = Palette.Foreground;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(1202, 610);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;
        SuspendLayout();

        LabelAt(this, "AKP05E Pro", 24, 20, 240, 36, Heading, Palette.Foreground);
        ButtonAt(this,"更新…",649,22,94,37,ShowUpdates);
        ButtonAt(this, "ノブ照明", 756, 22, 94, 37, ShowLighting);
        status = LabelAt(this, "", 860, 22, 110, 36, Small, Palette.Muted);
        status.TextAlign = ContentAlignment.MiddleRight;
        ButtonAt(this, "設定", 986, 22, 83, 37, ShowSettings);
        start = ButtonAt(this, "開始", 1083, 22, 95, 37, Toggle, true);
        profiles = ScopePanel(true,82,profileOrder);
        pages = ScopePanel(false,341,pageOrder);

        var board = new Surface(Palette.Surface, Palette.Border, 16);
        Place(this, board, 232, 82, 626, 257);
        LabelAt(board, "LCDキー", 20, 20, 77, 24, Small, Palette.Muted);
        for (int i = 0; i < keys.Length; i++)
            keys[i] = BoardItem(board, 0, i, 101 + i % 5 * 102, 16 + i / 5 * 61, 93, 54);
        LabelAt(board, "タッチバー", 20, 143, 78, 24, Small, Palette.Muted);
        for (int i = 0; i < taps.Length; i++)
            taps[i] = BoardItem(board, 1, i, 101 + i * 127, 140, 120, 43);
        LabelAt(board, "ノブ", 20, 202, 78, 24, Small, Palette.Muted);
        for (int i = 0; i < knobs.Length; i++)
            knobs[i] = BoardItem(board, 2, i, 137 + i * 127, 193, 49, 49);

        editor = new Surface(Palette.Surface, Palette.Border, 16);
        Place(this, editor, 232, 354, EditorWidth, 228);
        selectedName = LabelAt(editor, "", 18, 12, 178, 35, Body, Palette.Foreground);
        turnPanel = new Surface(Palette.Inset, Palette.Inset, 8);
        Place(editor, turnPanel, 18, 55, 174, 37);
        for (int i = 0; i < Directions.Length; i++)
        {
            int index = i;
            directions[i] = ButtonAt(turnPanel, Directions[i], 3 + i * 56, 3, 54, 31, () => Select(2, control, index));
        }
        showCaption = new CheckBox { Text = "機能名を表示", Font = Small, ForeColor = Palette.Foreground, AutoSize = false };
        Place(editor, showCaption, 18, 59, 174, 30);
        showCaption.CheckedChanged += delegate { if (!loading) ChangeCaption(); };
        actionLabel = LabelAt(editor, "", 209, 12, 394, 35, Body, Palette.Foreground);
        targetLabel = LabelAt(editor, "", 209, 49, 394, 20, Small, Palette.Muted);
        targetSecondLabel = LabelAt(editor, "出力 B", 410, 49, 195, 20, Small, Palette.Muted);
        target = MenuAt(editor, 209, 74, 396, 37, "対象");
        target.SelectedIndexChanged += delegate { MarkDirty(); };
        targetSecond = MenuAt(editor, 410, 74, 195, 37, "出力 B");
        targetSecond.SelectedIndexChanged += delegate { MarkDirty(); };
        valuePanel = FieldAt(editor, 209, 74, 308, 37, "対象", out value);
        value.TextChanged += delegate { MarkDirty(); };
        browse = ButtonAt(editor, "参照…", 525, 74, 80, 37, Browse);
        stepLabel = LabelAt(editor, "増減幅（%）", 209, 119, 102, 36, Small, Palette.Muted);
        stepPanel = FieldAt(editor, 316, 118, 75, 38, "増減幅（%）", out step);
        step.MaxLength = 2;
        step.TextChanged += delegate { MarkDirty(); };

        imageLabel = LabelAt(editor, "表示画像", 18, 119, 73, 36, Small, Palette.Muted);
        sampleButton = ButtonAt(editor, "サンプル…", 95, 119, 87, 37, PickSample);
        imageButton = ButtonAt(editor, "画像…", 189, 119, 86, 37, PickImage);
        removeImage = ButtonAt(editor, "画像を外す", 282, 119, 102, 37, RemoveImage);
        meterMode = MenuAt(editor, 393, 119, 212, 37, "タッチバーの音量表示");
        meterMode.SelectedIndexChanged += delegate { if (!loading && group == 1) SetMeterMode(); };
        error = LabelAt(editor, "", 18, 170, 384, 42, Small, Palette.Error);
        clear = ButtonAt(editor, "解除", 414, 173, 82, 38, () => SaveAction(true));
        save = ButtonAt(editor, "保存", 507, 173, 98, 38, () => SaveAction(false), true);

        var library = new Surface(Palette.Surface, Palette.Border, 16);
        Place(this, library, 874, 82, 304, 500);
        LabelAt(library, "アクション", 17, 14, 269, 33, Body, Palette.Foreground);
        TextBox search;
        FieldAt(library, 16, 53, 271, 36, "機能を検索", out search);
        search.HandleCreated += delegate { SendMessage(search.Handle, 0x1501, IntPtr.Zero, "機能を検索"); };
        action = new ActionLibrary { Font = Small };
        Place(library, action, 15, 101, 275, 382);
        action.ActionSelected += delegate { if (!loading) SetKind(); };
        search.TextChanged += delegate { action.Filter(search.Text); };
        AcceptButton = save;
        SetStatus("停止中", false, null);
        LoadScope();
        ResumeLayout(false);
    }

    internal static void Place(Control parent, Control item, int x, int y, int w, int h)
    {
        item.SetBounds(x, y, w, h);
        parent.Controls.Add(item);
    }
    internal static Label LabelAt(Control parent, string text, int x, int y, int w, int h, Font font, Color color)
    {
        var label = new Label { Text = text, Font = font, ForeColor = color, AutoEllipsis = true, BackColor = Color.Transparent,
                                TextAlign = ContentAlignment.MiddleLeft };
        Place(parent, label, x, y, w, h);
        return label;
    }
    internal static Tile ButtonAt(Control parent, string text, int x, int y, int w, int h, Action click, bool primary = false)
    {
        var tile = new Tile { Text = text, Font = Body, Primary = primary };
        tile.Click += delegate { click(); };
        Place(parent, tile, x, y, w, h);
        return tile;
    }
    private static Choice MenuAt(Control parent, int x, int y, int w, int h, string name)
    {
        var choice = new Choice(new string[0]) { Font = Body, AccessibleName = name };
        Place(parent, choice, x, y, w, h);
        return choice;
    }
    internal static Surface FieldAt(Control parent, int x, int y, int w, int h, string name, out TextBox input)
    {
        var panel = new Surface(Palette.Inset, Palette.Border, 8);
        input = new TextBox { BackColor = Palette.Inset, ForeColor = Palette.Foreground,
                              AccessibleName = name, BorderStyle = BorderStyle.None, Font = Body };
        Place(panel, input, 11, 10, w - 22, 24);
        Place(parent, panel, x, y, w, h);
        TextBox focus = input;
        panel.Click += delegate { focus.Focus(); };
        return panel;
    }
    private BindButton BoardItem(Control board, int kind, int index, int x, int y, int w, int h)
    {
        var item = new BindButton((index + 1).ToString(CultureInfo.InvariantCulture), kind == 2) {
            AccessibleName = GroupName(kind) + " " + (index + 1)
        };
        item.Click += delegate { Select(kind, index, 1); };
        if (kind != 2) EnableButtonDrag(item,kind,index);
        Place(board, item, x, y, w, h);
        return item;
    }

    private ScopeList ScopePanel(bool profile,int top,Tile[] order)
    {
        string name = profile ? "プロファイル" : "ページ";
        var panel = new Surface(Palette.Surface,Palette.Border,16);
        Place(this,panel,24,top,192,241);
        LabelAt(panel,name,13,8,118,34,Body,Palette.Foreground);
        var more = ButtonAt(panel,"…",148,10,31,27,() => Manage(profile));
        more.AccessibleName = name + "を管理";
        var list = new ScopeList(name) { Font = Small };
        Place(panel,list,10,47,172,151);
        list.SelectedIndexChanged += delegate { ChangeScope(profile); };
        order[0] = ButtonAt(panel,"↑",104,203,34,27,() => MoveScope(profile,-1));
        order[1] = ButtonAt(panel,"↓",145,203,34,27,() => MoveScope(profile,1));
        order[0].AccessibleName = name + "を上に移動";
        order[1].AccessibleName = name + "を下に移動";
        return list;
    }

    private sealed class ButtonDrag
    {
        internal readonly Page Page;
        internal readonly int Kind, Index;
        internal ButtonDrag(Page page,int kind,int index) { Page=page; Kind=kind; Index=index; }
    }

    private void EnableButtonDrag(BindButton tile,int kind,int index)
    {
        Point? origin = null;
        tile.AllowDrop = true;
        tile.MouseDown += (sender,e) => { origin = e.Button == MouseButtons.Left ? (Point?)e.Location : null; };
        tile.MouseUp += delegate { origin = null; };
        tile.MouseMove += (sender,e) => {
            if (!origin.HasValue || e.Button != MouseButtons.Left) return;
            Size threshold = SystemInformation.DragSize;
            if (Math.Abs(e.X-origin.Value.X) < threshold.Width/2 && Math.Abs(e.Y-origin.Value.Y) < threshold.Height/2) return;
            origin = null;
            int id = DeckLayout.Id(kind,index,1);
            Slot slot = Current.Get(id);
            if (state.Resolve(id) == null && (slot == null || slot.Image == null)) return;
            if (!LeaveEditor()) return;
            if (dirty) LoadSelection();
            tile.Capture = false;
            activeDrag = new ButtonDrag(Current,kind,index);
            try { tile.DoDragDrop("AKP05E Pro button",DragDropEffects.Move); }
            finally { activeDrag = null; }
        };
        DragEventHandler over = (sender,e) => {
            var drag = activeDrag;
            bool valid = drag != null && drag.Page == Current && (drag.Kind != kind || drag.Index != index);
            e.Effect = valid ? DragDropEffects.Move : DragDropEffects.None;
            tile.DropTarget = valid;
        };
        tile.DragEnter += over;
        tile.DragOver += over;
        tile.DragLeave += delegate { tile.DropTarget = false; };
        tile.DragDrop += (sender,e) => {
            tile.DropTarget = false;
            var drag = activeDrag;
            if (drag != null && drag.Page == Current && (drag.Kind != kind || drag.Index != index))
                MoveButton(drag.Kind,drag.Index,kind,index);
        };
    }

    private bool MoveButton(int sourceKind,int sourceIndex,int targetKind,int targetIndex)
    {
        int source = DeckLayout.Id(sourceKind,sourceIndex,1), targetId = DeckLayout.Id(targetKind,targetIndex,1);
        if (source == targetId) return false;
        Page page = Current;
        var slots = page.Slots.ToList();
        var global = state.GlobalActions.ToList();
        var managed = state.ImageSlots.ToList();
        bool previouslyDirty = selectionDirty;
        state.SwapButtons(source,targetId);
        foreach (int wire in new[] { DeckLayout.WireImage(sourceKind,sourceIndex), DeckLayout.WireImage(targetKind,targetIndex) })
            if (!state.ImageSlots.Contains(wire)) state.ImageSlots.Add(wire);
        if (SaveWorkspace())
        {
            group=targetKind; control=targetIndex; turn=1;
            LoadScope();
            return true;
        }
        page.Slots = slots;
        state.GlobalActions = global;
        state.ImageSlots = managed;
        selectionDirty = previouslyDirty;
        return false;
    }
    private static string GroupName(int kind) { return kind == 0 ? "LCDキー" : kind == 1 ? "タッチバー" : "ノブ"; }
    private int SelectedId { get { return DeckLayout.Id(group, control, turn); } }
    private Page Current { get { return state.Current.Current; } }
    private ActionKind Kind { get { return action.Current; } }

    private void Select(int kind, int index, int direction)
    {
        if ((group == kind && control == index && (kind != 2 || turn == direction)) || !LeaveEditor()) return;
        group = kind;
        control = index;
        turn = direction;
        LoadSelection();
    }
    private bool LeaveEditor()
    {
        StopRecord();
        if (!dirty) return true;
        if (confirming) return false;
        confirming = true;
        try
        {
            DialogResult answer = MessageBox.Show(this, "割り当てを保存しますか？", Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            return answer == DialogResult.No || (answer == DialogResult.Yes && SaveAction(false));
        }
        finally { confirming = false; }
    }
    private void ChangeScope(bool profile)
    {
        var menu = profile ? profiles : pages;
        if (loading || menu.SelectedIndex < 0) return;
        int index = menu.SelectedIndex;
        if (!LeaveEditor()) { LoadNavigation(); return; }
        if (profile) state.SelectedProfile = state.Profiles[index].Id;
        else state.Current.SelectedPage = state.Current.Pages[index].Id;
        selectionDirty = true;
        LoadScope();
    }
    private void Navigate(Binding binding)
    {
        if (closing || stopping || confirming || !LeaveEditor()) return;
        string before = Current.Id;
        state.Navigate(binding);
        if (before == Current.Id) return;
        selectionDirty = true;
        LoadScope();
    }
    private void LoadNavigation()
    {
        loading = true;
        profiles.SetOptions(state.Profiles.Select(p => p.Name).ToArray(), state.Profiles.IndexOf(state.Current));
        pages.SetOptions(state.Current.Pages.Select(p => p.Name).ToArray(), state.Current.Pages.IndexOf(Current));
        profileOrder[0].Enabled = profiles.SelectedIndex > 0;
        profileOrder[1].Enabled = profiles.SelectedIndex < state.Profiles.Count-1;
        pageOrder[0].Enabled = pages.SelectedIndex > 0;
        pageOrder[1].Enabled = pages.SelectedIndex < state.Current.Pages.Count-1;
        loading = false;
    }

    private bool MoveScope(bool profile,int offset)
    {
        int index = profile ? state.Profiles.IndexOf(state.Current) : state.Current.Pages.IndexOf(Current);
        int next = index + offset;
        int count = profile ? state.Profiles.Count : state.Current.Pages.Count;
        if (next < 0 || next >= count || !LeaveEditor()) return false;
        bool previousDirty = selectionDirty;
        if (profile) MoveItem(state.Profiles,index,next);
        else MoveItem(state.Current.Pages,index,next);
        if (SaveWorkspace()) { LoadScope(); return true; }
        if (profile) MoveItem(state.Profiles,next,index);
        else MoveItem(state.Current.Pages,next,index);
        selectionDirty = previousDirty;
        return false;
    }

    private static void MoveItem<T>(List<T> list,int before,int after)
    {
        T item = list[before];
        list.RemoveAt(before);
        list.Insert(after,item);
    }
    private void LoadScope()
    {
        Publish();
        LoadNavigation();
        LoadSelection();
    }
    private void Publish()
    {
        snapshot = new DeckSnapshot(state);
        if (session != null && !stopping) session.Refresh();
    }
    private void Manage(bool isProfile)
    {
        string heading = isProfile ? "プロファイル" : "ページ";
        Action<string> create = name => {
            if (isProfile)
            {
                Profile profile = Workspace.NewProfile(name);
                state.Profiles.Add(profile);
                state.SelectedProfile = profile.Id;
            }
            else
            {
                Page page = Workspace.NewPage(name);
                state.Current.Pages.Add(page);
                state.Current.SelectedPage = page.Id;
            }
        };
        var menu = new DeckMenu();
        menu.Items.Add("追加…", null, delegate {
            if (!LeaveEditor()) return;
            string name = Dialogs.Name(this, heading + "を追加", "");
            if (name == null) return;
            create(name);
            LoadScope();
            SaveWorkspace();
        });
        menu.Items.Add("複製…", null, delegate {
            if (!LeaveEditor()) return;
            string name = Dialogs.Name(this,heading + "を複製",CopyName(isProfile));
            if (name != null) DuplicateScope(isProfile,name);
        });
        menu.Items.Add("名前を変更…", null, delegate {
            if (!LeaveEditor()) return;
            string name = Dialogs.Name(this, "名前を変更", isProfile ? state.Current.Name : Current.Name);
            if (name == null) return;
            if (isProfile) state.Current.Name = name;
            else Current.Name = name;
            LoadScope();
            SaveWorkspace();
        });
        var remove = menu.Items.Add("削除…", null, delegate {
            if (!LeaveEditor()) return;
            if (MessageBox.Show(this, heading + "を削除しますか？", Text, MessageBoxButtons.YesNo,
                                MessageBoxIcon.Question) != DialogResult.Yes) return;
            if (isProfile) state.Profiles.Remove(state.Current);
            else state.Current.Pages.Remove(Current);
            state.SelectedProfile = state.Current.Id;
            state.Current.SelectedPage = Current.Id;
            LoadScope();
            SaveWorkspace();
        });
        remove.Enabled = isProfile ? state.Profiles.Count > 1 : state.Current.Pages.Count > 1;
        if (!isProfile)
            menu.Items.Add("旧版の割り当てを読み込む…", null, delegate { Import(); });
        menu.Closed += delegate { BeginInvoke((Action)(() => menu.Dispose())); };
        ScopeList parent = isProfile ? profiles : pages;
        menu.Show(parent,0,0);
    }

    private string CopyName(bool isProfile)
    {
        string source = (isProfile ? state.Current.Name : Current.Name) ?? (isProfile ? "プロファイル" : "ページ");
        var names = new HashSet<string>(isProfile ? state.Profiles.Select(profile => profile.Name)
            : state.Current.Pages.Select(page => page.Name),StringComparer.CurrentCultureIgnoreCase);
        for (int number = 1;; number++)
        {
            string suffix = number == 1 ? "（コピー）" : "（コピー " + number + "）";
            int length = Math.Min(source.Length,40-suffix.Length);
            if (length != 0 && char.IsHighSurrogate(source[length-1])) length--;
            string name = source.Substring(0,length) + suffix;
            if (!names.Contains(name)) return name;
        }
    }

    private bool DuplicateScope(bool isProfile,string name)
    {
        Profile profile = state.Current;
        Page current = profile.Current;
        string previousProfile = state.SelectedProfile, previousPage = profile.SelectedPage;
        bool wasDirty = selectionDirty;
        Profile profileCopy = null;
        Page pageCopy = null;
        if (isProfile)
        {
            profileCopy = profile.Duplicate(name);
            state.Profiles.Insert(state.Profiles.IndexOf(profile)+1,profileCopy);
            state.SelectedProfile = profileCopy.Id;
        }
        else
        {
            pageCopy = current.Duplicate(name);
            profile.Pages.Insert(profile.Pages.IndexOf(current)+1,pageCopy);
            profile.SelectedPage = pageCopy.Id;
        }
        if (SaveWorkspace()) { LoadScope(); return true; }
        if (profileCopy != null) state.Profiles.Remove(profileCopy);
        if (pageCopy != null) profile.Pages.Remove(pageCopy);
        state.SelectedProfile = previousProfile;
        profile.SelectedPage = previousPage;
        selectionDirty = wasDirty;
        return false;
    }

    private void Import()
    {
        if (!LeaveEditor()) return;
        using (var chooser = new OpenFileDialog { Filter = "割り当て (*.txt)|*.txt", RestoreDirectory = true })
        {
            if (chooser.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                if (Current.Slots.Count > 0 && MessageBox.Show(this, "同じ操作の割り当てを置き換えますか？", Text,
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                state.Import(chooser.FileName);
                LoadScope();
                SaveWorkspace();
            }
            catch (Exception e) { ShowError(e.Message); }
        }
    }
    private void LoadSelection()
    {
        StopRecord();
        loading = true;
        dirty = false;
        Slot slot = state.Current.Get(SelectedId);
        Binding binding = state.Resolve(SelectedId);
        ActionKind existing = binding == null ? ActionKind.None : binding.Kind;
        available = Enum.GetValues(typeof(ActionKind)).Cast<ActionKind>().Where(kind =>
            !Workspace.RemovedAction(kind) && (!KnobVolume.IsKind(kind) || group == 2 || existing == kind)).ToArray();
        action.SetActions(available, Names, existing);
        meterMode.Visible = group == 1;
        if (group == 1) SetMeterChoice();
        selectedName.Text = GroupName(group) + " " + (control + 1);
        turnPanel.Visible = group == 2;
        showCaption.Visible = group != 2;
        showCaption.Checked = slot != null && slot.ShowLabel;
        for (int i = 0; i < directions.Length; i++) directions[i].Selected = i == turn;
        LoadFields(binding);
        UpdateArtwork();
        ShowError("");
        loading = false;
        save.Enabled = group == 2 && existing == ActionKind.Media && binding.DirectionGroup == null;
        clear.Enabled = binding != null;
    }
    private void SetKind()
    {
        loading = true;
        LoadFields(null);
        loading = false;
        MarkDirty();
    }
    private void LoadFields(Binding binding)
    {
        StopRecord();
        var kind = Kind;
        bool volume = group == 2 && KnobVolume.IsKind(kind);
        bool pageKnob = group == 2 && kind == ActionKind.Page;
        bool mediaKnob = group == 2 && kind == ActionKind.Media;
        bool pair = kind == ActionKind.AudioOutput;
        bool rpc = kind == ActionKind.DiscordRpcMic || kind == ActionKind.DiscordRpcDeafen;
        actionLabel.Text = Names[(int)kind] + (volume ? "  ·  左− / 押ミュート / 右＋" : pageKnob ? "  ·  左 前 / 押 先頭 / 右 次" : "");
        bool keyboard = IsKeyboard(kind), path = IsPath(kind), appVolume = kind == ActionKind.AppVolume;
        bool chooser = (kind == ActionKind.Media && !mediaKnob) || kind == ActionKind.Profile || (kind == ActionKind.Page && !pageKnob) || pair;
        bool settings = kind == ActionKind.ObsReplay || kind == ActionKind.ObsScreenshot
            || kind == ActionKind.SpotifyVolume || rpc;
        target.Visible = chooser;
        targetSecond.Visible = pair;
        target.Width = (int)Math.Round((pair ? 194 : 396) * editor.Width / (double)EditorWidth);
        target.AccessibleName = pair ? "出力 A" : "対象";
        bool url = kind == ActionKind.OpenUrl;
        valuePanel.Visible = keyboard || path || appVolume || url;
        valuePanel.Width = (int)Math.Round((url ? 396 : 308)*editor.Width/(double)EditorWidth);
        value.Width = valuePanel.Width - value.Left*2;
        browse.Visible = (!url && valuePanel.Visible) || settings;
        targetLabel.Visible = chooser || valuePanel.Visible || mediaKnob;
        targetLabel.Width = target.Width;
        targetSecondLabel.Visible = pair;
        targetLabel.Text = mediaKnob ? "左 前の曲 / 押 再生・一時停止 / 右 次の曲"
            : pair ? "出力 A" : keyboard ? "キー" : path ? "パス" : appVolume ? "アプリ（.exe）" : url ? "URL" : "対象";
        browse.Text = keyboard ? "記録" : rpc || kind == ActionKind.SpotifyVolume ? "接続…" : settings ? "設定…" : kind == ActionKind.LaunchApp || appVolume ? "一覧…" : "参照…";
        stepLabel.Visible = stepPanel.Visible = volume;
        value.Text = binding == null ? "" : binding.Value ?? "";
        pickedApp = binding != null && kind == ActionKind.LaunchApp && binding.LabelA != null
            ? new ShellApps.Entry(binding.LabelA,binding.Value) : null;
        step.Text = KnobVolume.StepAt(Current, control, binding).ToString(CultureInfo.InvariantCulture);
        if (chooser) LoadTargets(kind, binding);
    }
    private void LoadTargets(ActionKind kind, Binding binding)
    {
        var labels = new List<string>();
        string first = binding == null ? null : binding.Value;
        string second = binding == null ? null : binding.OtherValue;
        targetValues = new List<string>();
        Action<string, string> add = (label, id) => { labels.Add(label); targetValues.Add(id); };
        if (kind == ActionKind.Media)
            for (int i = 0; i < MediaNames.Length; i++) add(MediaNames[i], MediaCodes[i]);
        if (kind == ActionKind.Profile)
        {
            if (group != 2 || first == "@next") add("次のプロファイル（循環）", "@next");
            foreach (Profile profile in state.Profiles) add(profile.Name, profile.Id);
        }
        if (kind == ActionKind.Page)
        {
            add("前のページ", "@previous");
            add("次のページ", "@next");
            foreach (Page page in state.Current.Pages) add(page.Name, page.Id);
        }
        if (kind == ActionKind.AudioOutput)
        {
            try { foreach (AudioActions.Output output in AudioActions.Outputs()) add(output.Name, output.Id); }
            catch (COMException e) { tips.SetToolTip(target, e.Message); }
            if (first == "@next") first = null;
        }
        if (first != null && !targetValues.Contains(first)) add(binding.LabelA ?? "利用できない対象", first);
        if (second != null && !targetValues.Contains(second)) add(binding.LabelB ?? "利用できない対象", second);
        int availableFirst = targetValues.Count == 0 ? -1 : 0;
        target.SetOptions(labels.ToArray(), first == null ? availableFirst : targetValues.IndexOf(first));
        if (kind == ActionKind.AudioOutput)
            targetSecond.SetOptions(labels.ToArray(), second == null ? (targetValues.Count > 1 && target.SelectedIndex == 0 ? 1 : availableFirst) : targetValues.IndexOf(second));
    }
    private static bool IsKeyboard(ActionKind kind) { return kind == ActionKind.Key || kind == ActionKind.Shortcut; }
    private static bool IsPath(ActionKind kind) { return kind == ActionKind.LaunchApp || kind == ActionKind.LaunchFolder || kind == ActionKind.LaunchFile; }
    private void MarkDirty()
    {
        if (loading) return;
        dirty = true;
        save.Enabled = true;
        ShowError("");
    }
    private Binding ReadAction()
    {
        ActionKind kind = Kind;
        if (kind == ActionKind.None) return null;
        var item = new Binding { Kind = kind };
        if (kind == ActionKind.OpenUrl)
        {
            item.Value = SiteIcons.WebAddress(value.Text).AbsoluteUri;
            Binding old = state.Resolve(SelectedId);
            if (old != null && old.Kind == kind && old.Value == item.Value) item.SiteIcon = old.SiteIcon;
            return item;
        }
        if (group == 2 && (kind == ActionKind.Page || kind == ActionKind.Media)) return item;
        if (kind == ActionKind.Media || kind == ActionKind.Profile || kind == ActionKind.Page || kind == ActionKind.AudioOutput)
        {
            if (target.SelectedIndex < 0) throw new FormatException("対象を選んでください。");
            item.Value = targetValues[target.SelectedIndex];
        }
        if (kind == ActionKind.AudioOutput)
        {
            if (targetSecond.SelectedIndex < 0 || targetSecond.SelectedIndex == target.SelectedIndex)
                throw new FormatException("異なる2つの出力を選んでください。");
            item.OtherValue = targetValues[targetSecond.SelectedIndex];
            item.LabelA = target.Text;
            item.LabelB = targetSecond.Text;
        }
        if (IsKeyboard(kind))
        {
            item.Value = value.Text.Trim();
            ushort[] combination = Program.ShortcutCodes(item.Value);
            if (kind == ActionKind.Key && combination.Length != 1) throw new FormatException("キーを1つ指定してください。");
        }
        if (IsPath(kind))
        {
            item.Value = value.Text.Trim();
            bool appLink = kind == ActionKind.LaunchApp && ShellApps.IsAppLink(item.Value);
            if (!appLink && (item.Value.Length == 0 || (kind == ActionKind.LaunchFolder ? !Directory.Exists(item.Value) : !File.Exists(item.Value))))
                throw new FormatException("フォルダーまたはファイルを選んでください。");
            if (!appLink) item.Value = Path.GetFullPath(item.Value);
            if (pickedApp != null && string.Equals(item.Value,pickedApp.Path,StringComparison.OrdinalIgnoreCase))
                item.LabelA = pickedApp.Name;
        }
        if (group == 2 && KnobVolume.IsKind(kind))
        {
            if (kind == ActionKind.AppVolume)
            {
                item.Value = Path.GetFileName(value.Text.Trim());
                if (string.IsNullOrWhiteSpace(item.Value) || !Path.GetExtension(item.Value).Equals(".exe",StringComparison.OrdinalIgnoreCase))
                    throw new FormatException("対象アプリの実行ファイル名を入力してください。");
            }
            int percent;
            if (!int.TryParse(step.Text, out percent) || percent < 1 || percent > 50)
                throw new FormatException("増減幅は1〜50で入力してください。");
            item.Step = percent;
        }
        return item;
    }
    private bool SaveAction(bool erase)
    {
        StopRecord();
        try
        {
            Binding next = erase ? null : ReadAction();
            Slot old = Current.Get(SelectedId);
            Binding previous = state.Resolve(SelectedId);
            Page page = Current;
            Profile profile = state.Current;
            var oldSlots = page.Slots.ToList();
            var oldNavigation = profile.Navigation.ToList();
            var oldGlobal = state.GlobalActions.ToList();
            bool assignMedia = group == 2 && next != null && next.Kind == ActionKind.Media;
            bool clearMedia = group == 2 && previous != null && previous.Kind == ActionKind.Media && previous.DirectionGroup != null;
            int wire = group != 2 ? DeckLayout.WireImage(group,control)
                : assignMedia || clearMedia ? DeckLayout.WireImage(1,control) : -1;
            bool managed = wire >= 0 && !state.ImageSlots.Contains(wire) && (next != null || previous != null);
            if (managed) state.ImageSlots.Add(wire);
            bool hadGlobal = state.GlobalActions.RemoveAll(slot => slot.Id == SelectedId) != 0;
            if (group == 2)
            {
                if (old != null && old.Action != null) RemoveLocalKnobGroup(page,old.Action);
                else if (!assignMedia)
                {
                    if (previous != null && previous.DirectionGroup != null)
                        profile.Navigation.RemoveAll(slot => slot.Action != null && slot.Action.DirectionGroup == previous.DirectionGroup);
                    else profile.Navigation.RemoveAll(slot => slot.Id == SelectedId);
                }
            }
            if (assignMedia)
                DeckFeatures.AssignMediaKnob(page,control);
            else if (group == 2 && next != null && KnobVolume.IsKind(next.Kind))
            {
                var ids = Enumerable.Range(0,3).Select(direction => DeckLayout.Id(2,control,direction)).ToArray();
                profile.Navigation.RemoveAll(slot => ids.Contains(slot.Id));
                KnobVolume.Assign(page,control,next);
            }
            else if (group == 2 && next != null && next.Kind == ActionKind.Page)
                DeckFeatures.AssignPageKnob(profile,control);
            else if (next != null && next.Kind == ActionKind.Profile && next.Value == "@next")
            {
                state.GlobalActions.Add(new Slot { Id = SelectedId, Action = next });
                page.Put(SelectedId,null,old == null ? null : old.Image);
            }
            else if (!hadGlobal || next != null)
                page.Put(SelectedId,next,old == null ? null : old.Image);
            if (!SaveWorkspace())
            {
                profile.Navigation = oldNavigation;
                state.GlobalActions = oldGlobal;
                page.Slots = oldSlots;
                if (managed) state.ImageSlots.Remove(wire);
                return false;
            }
            Publish();
            LoadSelection();
            if (next != null && next.Kind == ActionKind.OpenUrl && next.SiteIcon == null) FetchSiteIcon(next.Value);
            return true;
        }
        catch (Exception e) { ShowError(e.Message); return false; }
    }

    private static void RemoveLocalKnobGroup(Page page,Binding binding)
    {
        if (binding.VolumeGroup == null && binding.DirectionGroup == null) return;
        foreach (Slot member in page.Slots.Where(slot => slot.Action != null &&
            ((binding.VolumeGroup != null && slot.Action.VolumeGroup == binding.VolumeGroup)
             || (binding.DirectionGroup != null && slot.Action.DirectionGroup == binding.DirectionGroup))).ToArray())
            page.Put(member.Id,null,member.Image);
    }
    private bool SaveWorkspace()
    {
        try { state.Save(file); selectionDirty = false; return true; }
        catch (Exception e) { selectionDirty = true; ShowError("保存できません。 " + e.Message); return false; }
    }
    private async void FetchSiteIcon(string address)
    {
        try
        {
            string icon = await Task.Run(() => SiteIcons.Download(SiteIcons.WebAddress(address)));
            if (icon == null || IsDisposed || closing) return;
            var actions = state.Profiles.SelectMany(profile => profile.Pages)
                .SelectMany(page => page.Slots).Select(slot => slot.Action)
                .Where(binding => binding != null && binding.Kind == ActionKind.OpenUrl &&
                    binding.Value == address && binding.SiteIcon == null).Distinct().ToArray();
            if (actions.Length == 0) return;
            bool previousDirty = selectionDirty;
            foreach (var binding in actions) binding.SiteIcon = icon;
            if (SaveWorkspace()) { Publish(); UpdateArtwork(); }
            else
            {
                foreach (var binding in actions) binding.SiteIcon = null;
                selectionDirty = previousDirty;
            }
        }
        catch (Exception e) { if (!IsDisposed && !closing) ShowError(e.Message); }
    }

    private void Browse()
    {
        ActionKind kind = Kind;
        if (IsKeyboard(kind)) { ToggleRecord(); return; }
        if (kind == ActionKind.SpotifyVolume) { ConnectSpotify(); return; }
        if (kind == ActionKind.DiscordRpcMic || kind == ActionKind.DiscordRpcDeafen) { ConnectDiscord(); return; }
        if (kind == ActionKind.LaunchApp || kind == ActionKind.AppVolume)
        {
            var app = FeatureDialogs.ChooseApp(this,kind == ActionKind.AppVolume);
            if (app != null) { pickedApp = app; value.Text = app.Path; }
            return;
        }
        if (!IsPath(kind)) { ShowSettings(); return; }
        if (kind == ActionKind.LaunchFolder)
        {
            using (var dialog = new FolderBrowserDialog())
                if (dialog.ShowDialog(this) == DialogResult.OK) value.Text = dialog.SelectedPath;
            return;
        }
        using (var dialog = new OpenFileDialog {
            Filter = kind == ActionKind.LaunchFile ? "すべてのファイル (*.*)|*.*" : "プログラム (*.exe;*.lnk)|*.exe;*.lnk|すべてのファイル (*.*)|*.*",
            RestoreDirectory = true
        })
            if (dialog.ShowDialog(this) == DialogResult.OK)
                value.Text = dialog.FileName;
    }
    private void PickImage()
    {
        using (var chooser = new OpenFileDialog { Filter = "画像 (*.png;*.jpg;*.jpeg;*.bmp;*.gif)|*.png;*.jpg;*.jpeg;*.bmp;*.gif",
                                                  RestoreDirectory = true })
        {
            if (chooser.ShowDialog(this) != DialogResult.OK) return;
            try { SetImage(Artwork.Import(chooser.FileName, group == 1)); }
            catch (Exception e) { ShowError(e.Message); }
        }
    }
    private void PickSample()
    {
        bool dial = group == 2;
        bool remove;
        var picked = FeatureDialogs.ChooseIcon(this,dial,out remove);
        if (picked == null && !remove) return;
        if (!dial) { SetImage(SampleIcons.ImageData(picked,group == 1)); return; }
        string previous = Current.KnobIconAt(control);
        int wire = DeckLayout.WireImage(1,control);
        bool newlyManaged = picked != null && !state.ImageSlots.Contains(wire);
        if (newlyManaged) state.ImageSlots.Add(wire);
        Current.SetKnobIcon(control,picked == null ? null : picked.Id);
        if (!SaveWorkspace())
        {
            Current.SetKnobIcon(control,previous);
            if (newlyManaged) state.ImageSlots.Remove(wire);
            return;
        }
        Publish();
        UpdateArtwork();
    }
    private void RemoveImage() { SetImage(null); }
    private void SetImage(string data)
    {
        Slot slot = Current.Get(SelectedId);
        int wire = DeckLayout.WireImage(group, control);
        bool newlyManaged = data != null && !state.ImageSlots.Contains(wire);
        if (newlyManaged) state.ImageSlots.Add(wire);
        Current.Put(SelectedId, slot == null ? null : slot.Action, data);
        if (!SaveWorkspace())
        {
            if (newlyManaged) state.ImageSlots.Remove(wire);
            Current.Put(SelectedId, slot == null ? null : slot.Action, slot == null ? null : slot.Image);
            return;
        }
        Publish();
        UpdateArtwork();
    }
    private void ChangeCaption()
    {
        if (group == 2) return;
        var oldSlots = Current.Slots.ToList();
        Current.SetLabel(SelectedId,showCaption.Checked);
        if (SaveWorkspace()) { Publish(); UpdateArtwork(); }
        else
        {
            Current.Slots = oldSlots;
            loading = true;
            var slot = Current.Get(SelectedId);
            showCaption.Checked = slot != null && slot.ShowLabel;
            loading = false;
        }
    }

    private void UpdateArtwork()
    {
        imageLabel.Text = group == 2 ? "アイコン" : "表示画像";
        imageButton.Visible = removeImage.Visible = group != 2;
        Slot selected = Current.Get(SelectedId);
        removeImage.Enabled = selected != null && selected.Image != null;
        UpdateBoard(keys, 0);
        UpdateBoard(taps, 1);
        UpdateBoard(knobs, 2);
        UpdateVolumeTiles();
    }

    private void SetMeterChoice()
    {
        meterMode.SetOptions(new[] { "タッチバー：自動", "タッチバー：Windows音量", "タッチバー：オフ", "タッチバー：メディア", "タッチバー：ページ" },
                             (int)Current.MeterAt(control));
    }

    private void SetMeterMode()
    {
        if (meterMode.SelectedIndex < 0) return;
        StripMeterMode previous = Current.MeterAt(control);
        var mode = (StripMeterMode)meterMode.SelectedIndex;
        if (previous == mode) return;
        int wire = DeckLayout.WireImage(1, control);
        bool manage = !state.ImageSlots.Contains(wire) &&
            (mode == StripMeterMode.Media || mode == StripMeterMode.Page || snapshot.MeterSources[control] != null
                || snapshot.PageSections[control] || snapshot.MediaSections[control]);
        if (manage) state.ImageSlots.Add(wire);
        Current.SetMeter(control, mode);
        if (!SaveWorkspace())
        {
            if (manage) state.ImageSlots.Remove(wire);
            Current.SetMeter(control, previous);
            loading = true;
            SetMeterChoice();
            loading = false;
            return;
        }
        Publish();
        UpdateVolumeTiles();
    }

    private void UpdateVolumeTiles()
    {
        DeckSnapshot current = snapshot;
        MeterSample sample = session == null ? null : session.Meters;
        LiveStatus live = sample == null ? null : sample.Status;
        for (int i = 0; i < taps.Length; i++)
        {
            taps[i].SetCard(StripCard.At(current,live,DeckLayout.WireImage(1,i)));
            taps[i].SetMeter(current.MeterSources[i], sample == null ? null : sample.At(current, i));
        }
        UpdateIcons(keys,0,live);
        UpdateIcons(taps,1,live);
    }
    private void UpdateIcons(BindButton[] cells,int kind,LiveStatus live)
    {
        for (int i = 0;i < cells.Length;i++)
        {
            int wire = DeckLayout.WireImage(kind,i);
            cells[i].SetIcon(DeckFeatures.ButtonIcon(snapshot,live,wire),snapshot.PictureLabels[wire]);
        }
    }
    private void UpdateBoard(BindButton[] cells, int kind)
    {
        for (int i = 0; i < cells.Length; i++)
        {
            int id = DeckLayout.Id(kind,i,1);
            cells[i].Selected = group == kind && control == i;
            cells[i].Caption = kind == 2 ? "" : Describe(state.Resolve(id));
            cells[i].Assigned = kind == 2 && Enumerable.Range(0, 3).Any(t => state.Resolve(DeckLayout.Id(kind, i, t)) != null);
            cells[i].SetArtwork(kind == 2 ? snapshot.KnobPictures[i] : snapshot.Images[DeckLayout.WireImage(kind,i)]);
            tips.SetToolTip(cells[i], cells[i].Caption);
        }
    }
    private string Describe(Binding binding)
    {
        if (binding == null) return "";
        if (IsKeyboard(binding.Kind)) return binding.Value;
        if (IsPath(binding.Kind)) return binding.LabelA ?? Path.GetFileName(binding.Value);
        if (binding.Kind == ActionKind.Media)
        {
            int i = Array.IndexOf(MediaCodes, binding.Value);
            if (i >= 0) return MediaNames[i];
        }
        return Names[(int)binding.Kind];
    }
    private void ShowUpdates()
    {
        string installed = typeof(Configurator).Assembly.Location;
        var update = UpdateDialog.Show(this,installed);
        if (update == null) return;
        bool handedOff = false;
        try
        {
            if (!LeaveEditor()) return;
            if (dirty) LoadSelection();
            if (selectionDirty && !SaveWorkspace()) return;
            GitHubUpdates.StartWorker(update.Item1,installed,update.Item2);
            handedOff = true;
            ExitFromTray();
        }
        catch (Exception e) { ShowError(e.Message); }
        finally { if (!handedOff) GitHubUpdates.Discard(update.Item1); }
    }

    private void ShowSettings()
    {
        IntegrationSettings settings = Dialogs.Settings(this, state.Settings);
        if (settings == null) return;
        IntegrationSettings previous = state.Settings;
        state.Settings = settings;
        if (SaveWorkspace())
        {
            Publish();
            ConfigureStartup();
        }
        else state.Settings = previous;
    }

    private void ConnectDiscord()
    {
        var target = FeatureDialogs.ConnectDiscord(this,discord,state.Settings.Discord);
        if (target == null) return;
        var previous = state.Settings;
        state.Settings = previous.WithDiscord(target);
        if (SaveWorkspace()) Publish();
        else state.Settings = previous;
    }

    private void ShowLighting()
    {
        Profile profile = state.Current;
        var target = FeatureDialogs.Lighting(this,profile.Lighting,profile.Name);
        if (target == null) return;
        var previous = profile.Lighting;
        profile.Lighting = target;
        if (SaveWorkspace()) Publish();
        else profile.Lighting = previous;
    }

    private void ConnectSpotify()
    {
        SpotifyTarget target = Dialogs.Spotify(this,spotify,state.Settings.Spotify);
        if (target == null) return;
        IntegrationSettings previous = state.Settings;
        state.Settings = previous.WithSpotify(target);
        if (SaveWorkspace()) Publish();
        else state.Settings = previous;
    }
    private void ToggleRecord()
    {
        if (recording) { StopRecord(); return; }
        value.Focus();
        value.SelectAll();
        recording = true;
        browse.Text = "中止";
        browse.Selected = true;
    }
    private void StopRecord()
    {
        if (!recording) return;
        recording = false;
        browse.Text = "記録";
        browse.Selected = false;
    }
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (!recording) return base.ProcessCmdKey(ref msg, keyData);
        Keys key = keyData & Keys.KeyCode;
        if (key == Keys.Escape) { StopRecord(); return true; }
        if (key == Keys.ShiftKey || key == Keys.ControlKey || key == Keys.Menu || key == Keys.LWin || key == Keys.RWin) return true;
        int code = (int)key;
        if (code <= 0 || code >= 255) return true;
        var tokens = new List<string>();
        if (Kind == ActionKind.Shortcut)
        {
            if ((keyData & Keys.Control) != 0) tokens.Add("Ctrl");
            if ((keyData & Keys.Alt) != 0) tokens.Add("Alt");
            if ((keyData & Keys.Shift) != 0) tokens.Add("Shift");
        }
        string name = Enum.GetName(typeof(Keys), key);
        string terminal = ((code >= 0x30 && code <= 0x39) || (code >= 0x41 && code <= 0x5A))
            ? ((char)code).ToString() : name != null && Program.KeyCode(name) != 0 ? name : "VK_" + code.ToString("X2");
        tokens.Add(terminal);
        StopRecord();
        value.Text = string.Join(" + ", tokens);
        value.SelectionStart = value.TextLength;
        return true;
    }
    private void SetStatus(string label, bool connected, string detail)
    {
        status.Text = "●  " + label;
        status.ForeColor = connected ? Palette.Ready : Palette.Muted;
        tips.SetToolTip(status, detail);
        if (tray != null) tray.Text = "AKP05E Pro · " + label;
    }
    private void ShowError(string message) { error.Text = message; tips.SetToolTip(error, message); }
    private void Toggle()
    {
        if (session != null)
        {
            stopping = true;
            session.Stop();
            start.Enabled = false;
            return;
        }
        if (dirty && !SaveAction(false)) return;
        start.Text = "停止";
        lastError = null;
        SetStatus("接続待ち", false, null);
        var worker = new DeckSession(() => snapshot, action => Post(() => Navigate(action)),
            (connected, detail) => Post(() => { if (!stopping) SetStatus(connected ? "接続済み" : "接続待ち", connected, detail); }),
            message => {
                if (lastError == message) return;
                lastError = message;
                Post(() => ShowError(message));
            }, () => Post(Finish), () => Post(() => { if (Visible) UpdateVolumeTiles(); }), spotify, discord);
        session = worker;
        worker.Start();
    }
    private void Finish()
    {
        session.Release();
        session = null;
        stopping = false;
        start.Enabled = true;
        start.Text = "開始";
        SetStatus("停止中", false, null);
        UpdateVolumeTiles();
        if (closing) Close();
    }
    private void Post(Action action)
    {
        try { BeginInvoke(action); }
        catch (InvalidOperationException) { }
    }
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (windowIcon == null) { windowIcon = Icon.ExtractAssociatedIcon(typeof(BindingsWindow).Assembly.Location); Icon = windowIcon; }
        int dark = 1;
        DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
    }

    internal void StartInTray(bool launchedAtSignIn)
    {
        // A hidden form still needs its handle to receive tray commands and worker callbacks.
        if (!IsHandleCreated) CreateHandle();
        trayMenu = new ContextMenuStrip { ShowImageMargin = false };
        trayMenu.Items.Add("開く", null, delegate { OpenFromTray(); });
        trayMenu.Items.Add("終了", null, delegate { ExitFromTray(); });
        tray = new NotifyIcon { Icon = windowIcon ?? SystemIcons.Application, ContextMenuStrip = trayMenu,
                                Text = "AKP05E Pro", Visible = true };
        tray.MouseDoubleClick += delegate(object sender, MouseEventArgs e) {
            if (e.Button == MouseButtons.Left) OpenFromTray();
        };
        if (!launchedAtSignIn) ConfigureStartup();
        Toggle();
    }

    private void ConfigureStartup()
    {
        try { WindowsStartup.Apply(StartsWithWindows, typeof(BindingsWindow).Assembly.Location); }
        catch (Exception e)
        {
            if (!(e is IOException || e is UnauthorizedAccessException || e is ArgumentException
                                  || e is System.Security.SecurityException)) throw;
            ShowError("自動起動を更新できません。 " + e.Message);
        }
    }

    private void OpenFromTray()
    {
        if (closing) return;
        restoring = true;
        try
        {
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
            UpdateVolumeTiles();
        }
        finally { restoring = false; }
    }

    private void HideToTray()
    {
        StopRecord();
        Hide();
    }

    private void ExitFromTray()
    {
        if (closing) return;
        if (dirty) OpenFromTray();
        exitRequested = true;
        Close();
        if (!closing) exitRequested = false;
    }

    protected override void WndProc(ref Message m)
    {
        const int SystemCommand = 0x0112;
        const long Minimize = 0xf020;
        if (tray != null && m.Msg == SystemCommand && (m.WParam.ToInt64() & 0xfff0L) == Minimize)
        {
            HideToTray();
            return;
        }
        if (m.Msg != 0 && m.Msg == Configurator.ActivateWindow && tray != null)
        {
            OpenFromTray();
            return;
        }
        base.WndProc(ref m);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (tray != null && !restoring && WindowState == FormWindowState.Minimized) HideToTray();
    }

    protected override void OnDeactivate(EventArgs e) { StopRecord(); base.OnDeactivate(e); }
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Shutdown can arrive while an explicit exit is still waiting for the HID worker.
        bool shutdown = e.CloseReason == CloseReason.WindowsShutDown || e.CloseReason == CloseReason.TaskManagerClosing;
        if (!shutdown && tray != null && e.CloseReason == CloseReason.UserClosing && !exitRequested && !closing)
        {
            e.Cancel = true;
            HideToTray();
        }
        else if (!closing || shutdown)
        {
            if (!shutdown && !LeaveEditor()) e.Cancel = true;
            else
            {
                closing = true;
                if (selectionDirty && !SaveWorkspace() && !shutdown)
                {
                    closing = false;
                    e.Cancel = true;
                    if (tray != null) OpenFromTray();
                }
                if (closing && session != null)
                {
                    stopping = true;
                    session.Stop();
                    if (!shutdown && tray != null) e.Cancel = true;
                }
            }
        }
        else if (session != null)
        {
            e.Cancel = true;
        }
        base.OnFormClosing(e);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (tray != null) { tray.Visible = false; tray.Dispose(); tray = null; }
            if (trayMenu != null) { trayMenu.Dispose(); trayMenu = null; }
            tips.Dispose();
        }
        base.Dispose(disposing);
        if (disposing && windowIcon != null) { windowIcon.Dispose(); windowIcon = null; }
    }
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wparam, string text);
}
