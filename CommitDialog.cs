using System.Text;
using System.Text.RegularExpressions;

namespace GitKontrol;

/// <summary>Bir repoda dosya seçip commit (ve isteğe bağlı push) yapılan pencere.</summary>
class CommitDialog : Form
{
    readonly string repoPath, repoName;
    readonly HashSet<string>? preselect;
    RepoInfo? info;
    bool lockAll;        // merge sırasında tüm dosyalar birlikte commit edilmeli
    bool hasRemote;

    public List<string> LogLines { get; } = new();
    public bool Committed { get; private set; }
    public bool Pushed { get; private set; }
    public bool CancelAll { get; private set; }

    readonly Label header = new() { Dock = DockStyle.Top, Height = 30, Font = new Font("Segoe UI Semibold", 11f), TextAlign = ContentAlignment.MiddleLeft };
    readonly Label warn = new() { Dock = DockStyle.Top, AutoSize = true, ForeColor = Color.FromArgb(185, 28, 28), Padding = new Padding(0, 0, 0, 6), MaximumSize = new Size(1200, 0) };
    readonly ListView files = new() { View = View.Details, CheckBoxes = true, FullRowSelect = true, Dock = DockStyle.Fill, HideSelection = false };
    readonly CheckBox allChk = new() { Text = "Tümünü seç", AutoSize = true, Checked = true };
    readonly Label countLabel = new() { AutoSize = true, Padding = new Padding(10, 4, 0, 0) };
    readonly RichTextBox diff = new() { Dock = DockStyle.Fill, ReadOnly = true, Font = new Font("Consolas", 9f), WordWrap = false, BackColor = SystemColors.Window, BorderStyle = BorderStyle.FixedSingle };
    readonly TextBox message = new() { Multiline = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical, AcceptsReturn = true, PlaceholderText = "Commit mesajı: ilk satıra kısa bir özet yazın (ör. \"Giriş ekranı düzeltildi\")" };
    readonly CheckBox rebaseChk = new() { Text = "Push'tan önce uzaktaki yeni commit'leri al (pull --rebase)", AutoSize = true, Visible = false, Checked = true, Padding = new Padding(0, 5, 10, 0) };
    readonly Button commitBtn = new() { Text = "Commit", AutoSize = true, Padding = new Padding(8, 2, 8, 2) };
    readonly Button commitPushBtn = new() { Text = "Commit + Push", AutoSize = true, Padding = new Padding(8, 2, 8, 2) };
    readonly Button cancelBtn = new() { Text = "Vazgeç", AutoSize = true };
    readonly Button cancelAllBtn = new() { Text = "Kalanların hepsini bırak", AutoSize = true, Visible = false };
    readonly Label status = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Color.FromArgb(185, 28, 28) };

    static readonly Regex SecretName = new(@"(^|/)(\.env(\.(?!example|sample|template)[^/]*)?|.*\.(pem|key|p12|pfx|keystore|jks)|id_(rsa|ed25519|ecdsa)[^/]*|credentials[^/]*\.json|service[-_]?account[^/]*\.json|.*secret[^/]*)$", RegexOptions.IgnoreCase);
    const long WarnSize = 50L * 1024 * 1024, MaxSize = 100L * 1024 * 1024;

    public CommitDialog(string repoPath, string repoName, HashSet<string>? preselect, string? progressText, bool multiple)
    {
        this.repoPath = repoPath;
        this.repoName = repoName;
        this.preselect = preselect;
        Text = "Commit + Push — " + repoName + (progressText != null ? $"  ({progressText})" : "");
        Font = new Font("Segoe UI", 9.75f);
        Size = new Size(1150, 760);
        MinimumSize = new Size(800, 500);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        Padding = new Padding(10);
        cancelAllBtn.Visible = multiple;

        files.Columns.Add("Dosya", 200);
        files.Columns.Add("Durum", 175);
        files.Columns.Add("Boyut", 65, HorizontalAlignment.Right);
        files.Columns.Add("Uyarı", 150);

        var fileTop = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        fileTop.Controls.AddRange(new Control[] { allChk, countLabel });
        var left = new Panel { Dock = DockStyle.Fill };
        left.Controls.Add(files);
        left.Controls.Add(fileTop);

        var diffLabel = new Label { Dock = DockStyle.Top, Height = 24, Text = "Değişiklik önizlemesi (dosya seçin):", TextAlign = ContentAlignment.BottomLeft };
        var right = new Panel { Dock = DockStyle.Fill };
        right.Controls.Add(diff);
        right.Controls.Add(diffLabel);

        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical };
        split.Panel1.Controls.Add(left);
        split.Panel2.Controls.Add(right);

        var msgLabel = new Label { Dock = DockStyle.Top, Height = 24, Text = "Commit mesajı:", TextAlign = ContentAlignment.BottomLeft };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
        buttons.Controls.AddRange(new Control[] { cancelBtn, cancelAllBtn, commitPushBtn, commitBtn, rebaseChk });
        var buttonRow = new Panel { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(0, 6, 0, 0) };
        buttonRow.Controls.Add(status);
        buttonRow.Controls.Add(buttons);
        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 150 };
        bottom.Controls.Add(message);
        bottom.Controls.Add(msgLabel);
        bottom.Controls.Add(buttonRow);

        Controls.Add(split);
        Controls.Add(bottom);
        Controls.Add(warn);
        Controls.Add(header);
        AcceptButton = null;
        CancelButton = cancelBtn;

        allChk.CheckedChanged += (_, _) =>
        {
            if (lockAll) { allChk.Checked = true; return; }
            files.BeginUpdate();
            foreach (ListViewItem i in files.Items) i.Checked = allChk.Checked;
            files.EndUpdate();
        };
        files.ItemCheck += (_, e) => { if (lockAll) e.NewValue = CheckState.Checked; };
        files.ItemChecked += (_, _) => UpdateCount();
        files.SelectedIndexChanged += async (_, _) =>
        {
            if (files.SelectedItems.Count == 1 && files.SelectedItems[0].Tag is StatusEntry e) await ShowDiffAsync(e);
        };
        commitBtn.Click += async (_, _) => await RunAsync(push: false);
        commitPushBtn.Click += async (_, _) => await RunAsync(push: true);
        cancelBtn.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        cancelAllBtn.Click += (_, _) => { CancelAll = true; DialogResult = DialogResult.Cancel; Close(); };
        Shown += async (_, _) =>
        {
            split.SplitterDistance = (int)(split.Width * 0.5);
            await LoadAsync();
        };
    }

    void UpdateCount()
    {
        countLabel.Text = $"{files.CheckedItems.Count} / {files.Items.Count} dosya seçili";
    }

    async Task LoadAsync()
    {
        SetUi(false);
        status.Text = "Yükleniyor…";
        info = await Task.Run(() => RepoInfo.CheckAsync(repoPath, repoName, fetch: false));
        hasRemote = (await Git.RunAsync(repoPath, "remote")).Out.Trim() != "";
        status.Text = "";
        header.Text = $"{repoName}   ·   dal: {info.Branch}" + (info.Upstream != "" ? $" → {info.Upstream}" : "  (uzak dal yok)") +
                      (info.Ahead > 0 ? $"   ·   push bekleyen {info.Ahead} commit" : "") +
                      (info.Behind > 0 ? $"   ·   uzakta {info.Behind} yeni commit" : "");

        var warnings = new List<string>();
        bool blockCommit = false, blockPush = false;
        if (info.Operation is "rebase" or "cherry-pick" or "revert")
        {
            warnings.Add($"⚠ Yarım kalmış {info.Operation} var. Buradan commit yapılamaz: terminalde 'git {info.Operation} --continue' ya da '--abort' kullanın.");
            blockCommit = blockPush = true;
        }
        else if (info.Operation == "merge")
        {
            lockAll = true;
            warnings.Add("⚠ Yarım kalmış merge var: bu commit merge'ü tamamlar, tüm dosyalar birlikte commit edilir.");
            var unresolved = info.ConflictFiles.Where(HasConflictMarkers).ToList();
            if (unresolved.Count > 0)
            {
                warnings.Add($"⚠ Çakışma işaretleri (<<<<<<< / >>>>>>>) hâlâ duran dosyalar var: {string.Join(", ", unresolved.Take(5))}. Önce bunları düzenleyin.");
                blockCommit = true;
            }
        }
        if (info.State == RepoState.Detached) { warnings.Add("⚠ Bir dalda değilsiniz (detached HEAD): push yapılamaz."); blockPush = true; }
        else if (!hasRemote) { warnings.Add("Bu reponun uzak adresi (remote) yok: sadece yerel commit yapılabilir."); blockPush = true; }
        else if (info.Upstream == "") warnings.Add($"Uzak dal yok: ilk push 'origin/{info.Branch}' olarak açılacak.");
        if (info.Behind > 0 && !blockPush && info.Operation == "")
        {
            warnings.Add($"Uzakta {info.Behind} yeni commit var: doğrudan push reddedilir. Aşağıdaki 'pull --rebase' seçeneği açık kalırsa önce onlar alınır; çakışma çıkarsa işlem geri alınır.");
            rebaseChk.Visible = true;
        }

        files.BeginUpdate();
        files.Items.Clear();
        int flagged = 0;
        foreach (var e in info.Changes)
        {
            var full = Path.Combine(repoPath, e.Path.TrimEnd('/').Replace('/', '\\'));
            long size = -1;
            try { if (File.Exists(full)) size = new FileInfo(full).Length; } catch { }
            var (text, color, _) = MainForm.Describe(e.X, e.Y, e.Path.EndsWith('/'));
            var flags = new List<string>();
            bool secret = SecretName.IsMatch(e.Path.TrimEnd('/'));
            if (secret) flags.Add("gizli bilgi olabilir");
            if (size > MaxSize) flags.Add("100 MB üstü, GitHub reddeder");
            else if (size > WarnSize) flags.Add("çok büyük");
            var item = new ListViewItem(new[] { (e.Orig != null ? e.Orig + " → " : "") + e.Path, text, size < 0 ? "" : FormatSize(size), string.Join(", ", flags) })
            {
                Tag = e,
                UseItemStyleForSubItems = false,
            };
            item.SubItems[1].ForeColor = color;
            item.SubItems[3].ForeColor = Color.FromArgb(185, 28, 28);
            // Riskli dosyalar varsayılan olarak seçili gelmez
            item.Checked = lockAll || (preselect != null ? preselect.Contains(e.Path) : !(secret || size > MaxSize));
            if (flags.Count > 0) flagged++;
            files.Items.Add(item);
        }
        files.EndUpdate();
        if (flagged > 0 && !lockAll) warnings.Add($"⚠ {flagged} dosya riskli görünüyor (şifre/anahtar dosyası ya da çok büyük); bunlar seçili gelmedi, isterseniz kendiniz işaretleyin.");
        UpdateCount();

        if (info.Changes.Count == 0)
        {
            blockCommit = true;
            if (info.Ahead > 0 && !blockPush)
            {
                commitPushBtn.Text = $"Sadece Push ({info.Ahead} commit)";
                warnings.Add("Commit edilecek değişiklik yok; push bekleyen commit'ler gönderilebilir.");
            }
            else { blockPush = true; warnings.Add("Commit ya da push edilecek bir şey yok."); }
        }

        warn.Text = string.Join("\n", warnings);
        SetUi(true);
        commitBtn.Enabled = !blockCommit;
        commitPushBtn.Enabled = !blockPush && !(blockCommit && info.Changes.Count > 0);
        message.Enabled = info.Changes.Count > 0 && !blockCommit;
        if (info.Operation == "merge" && message.Text == "")
        {
            try
            {
                var gd = (await Git.RunAsync(repoPath, "rev-parse", "--git-dir")).Out.Trim();
                var mm = Path.Combine(Path.IsPathRooted(gd) ? gd : Path.Combine(repoPath, gd), "MERGE_MSG");
                if (File.Exists(mm)) message.Text = string.Join("\r\n", File.ReadAllLines(mm).Where(l => !l.StartsWith('#'))).Trim();
            }
            catch { }
        }
        if (message.Enabled) message.Focus();
        if (files.Items.Count > 0) files.Items[0].Selected = true;
    }

    bool HasConflictMarkers(string rel)
    {
        try
        {
            var text = File.ReadAllText(Path.Combine(repoPath, rel.Replace('/', '\\')));
            return Regex.IsMatch(text, @"^<{7}( |$)", RegexOptions.Multiline) && Regex.IsMatch(text, @"^>{7}( |$)", RegexOptions.Multiline);
        }
        catch { return false; }
    }

    static string FormatSize(long b) => b switch
    {
        < 1024 => $"{b} B",
        < 1024 * 1024 => $"{b / 1024.0:0.#} KB",
        _ => $"{b / 1024.0 / 1024.0:0.#} MB",
    };

    async Task ShowDiffAsync(StatusEntry e)
    {
        string text;
        var full = Path.Combine(repoPath, e.Path.TrimEnd('/').Replace('/', '\\'));
        if (e.X == '?')
        {
            if (Directory.Exists(full))
            {
                var list = Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories).Take(200).Select(f => "+ " + Path.GetRelativePath(repoPath, f)).ToList();
                text = "Yeni klasör, içindekiler:\n" + string.Join("\n", list);
            }
            else text = ReadNewFile(full);
        }
        else
        {
            var args = new List<string> { "diff", "HEAD", "--" };
            if (e.Orig != null) args.Add(e.Orig);
            args.Add(e.Path);
            var d = await Git.RunAsync(repoPath, args.ToArray());
            if (!d.Ok) d = await Git.RunAsync(repoPath, "diff", "--cached", "--", e.Path); // henüz hiç commit yoksa
            text = d.Out.Trim() == "" ? (e.Y == 'D' || e.X == 'D' ? "Dosya silinmiş." : "Fark yok (yalnızca izin/satır sonu değişikliği olabilir).") : d.Out;
        }
        ShowColored(text);
    }

    static string ReadNewFile(string path)
    {
        try
        {
            var bytes = new byte[8192];
            int n;
            using (var fs = File.OpenRead(path)) n = fs.Read(bytes, 0, bytes.Length);
            if (Array.IndexOf(bytes, (byte)0, 0, n) >= 0) return "Yeni ikili dosya (önizleme yok).";
            var lines = File.ReadLines(path).Take(400).Select(l => "+" + l);
            return "Yeni dosya:\n" + string.Join("\n", lines);
        }
        catch (Exception ex) { return "Okunamadı: " + ex.Message; }
    }

    void ShowColored(string text)
    {
        var lines = text.Replace("\r", "").Split('\n');
        if (lines.Length > 3000) lines = lines.Take(3000).Append("… (devamı kesildi)").ToArray();
        diff.SuspendLayout();
        diff.Clear();
        var green = Color.FromArgb(22, 128, 61);
        var red = Color.FromArgb(185, 28, 28);
        var blue = Color.FromArgb(37, 99, 235);
        foreach (var l in lines)
        {
            diff.SelectionColor = l.StartsWith("+++") || l.StartsWith("---") ? Color.Gray
                : l.StartsWith('+') ? green
                : l.StartsWith('-') ? red
                : l.StartsWith("@@") ? blue
                : l.StartsWith("diff ") || l.StartsWith("index ") ? Color.Gray
                : SystemColors.WindowText;
            diff.AppendText(l + "\n");
        }
        diff.SelectionStart = 0;
        diff.ScrollToCaret();
        diff.ResumeLayout();
    }

    void SetUi(bool enabled)
    {
        foreach (var c in new Control[] { files, allChk, message, commitBtn, commitPushBtn, rebaseChk, cancelAllBtn }) c.Enabled = enabled;
        UseWaitCursor = !enabled;
    }

    void Fail(string msg)
    {
        status.ForeColor = Color.FromArgb(185, 28, 28);
        status.Text = msg;
    }

    void Progress(string msg)
    {
        status.ForeColor = SystemColors.ControlText;
        status.Text = msg;
        status.Refresh();
    }

    static string PathList(IEnumerable<StatusEntry> entries) =>
        string.Join("\0", entries.SelectMany(e => e.Orig != null ? new[] { e.Path, e.Orig } : new[] { e.Path }).Select(p => p.TrimEnd('/'))) + "\0";

    async Task RunAsync(bool push)
    {
        if (info == null) return;
        var selected = files.CheckedItems.Cast<ListViewItem>().Select(i => (StatusEntry)i.Tag!).ToList();
        bool doCommit = info.Changes.Count > 0;
        var msg = message.Text.Trim();
        if (doCommit && selected.Count == 0) { Fail("Commit için en az bir dosya seçin."); return; }
        if (doCommit && msg == "") { Fail("Commit mesajı yazın."); message.Focus(); return; }

        SetUi(false);
        bool keepOpen = true;
        try
        {
            if (doCommit)
            {
                bool all = selected.Count == info.Changes.Count;
                Progress("Dosyalar ekleniyor (git add)…");
                var add = all
                    ? await Git.RunAsync(repoPath, 120_000, "add", "-A")
                    : await Git.RunWithInputAsync(repoPath, 120_000, PathList(selected), "add", "-A", "--pathspec-from-file=-", "--pathspec-file-nul");
                if (!add.Ok) { Fail("git add başarısız: " + RepoInfo.FirstLine(add.Message)); return; }

                var msgFile = Path.GetTempFileName();
                File.WriteAllText(msgFile, msg.Replace("\r\n", "\n") + "\n", new UTF8Encoding(false));
                try
                {
                    Progress("Commit ediliyor…");
                    // Bir kısmı seçildiyse yalnızca o dosyalar commit edilir; diğer stage'li dosyalara dokunulmaz
                    var c = all
                        ? await Git.RunAsync(repoPath, 120_000, "commit", "-F", msgFile)
                        : await Git.RunWithInputAsync(repoPath, 120_000, PathList(selected), "commit", "-F", msgFile, "--pathspec-from-file=-", "--pathspec-file-nul");
                    if (!c.Ok) { Fail("Commit başarısız: " + Git.ClassifyCommitError(c.Err + "\n" + c.Out)); return; }
                    Committed = true;
                    var first = c.Out.Split('\n').FirstOrDefault(l => l.StartsWith('['))?.Trim() ?? "";
                    LogLines.Add($"  ✓ {repoName}: commit {first} ({selected.Count} dosya)");
                }
                finally { try { File.Delete(msgFile); } catch { } }
            }

            if (push)
            {
                if (rebaseChk.Visible && rebaseChk.Checked)
                {
                    Progress("Uzaktaki yeni commit'ler alınıyor (pull --rebase)…");
                    var pr = await Git.RunAsync(repoPath, 180_000, "pull", "--rebase", "--autostash");
                    var raw = pr.Err + "\n" + pr.Out;
                    if (!pr.Ok)
                    {
                        var now = await RepoInfo.CheckAsync(repoPath, repoName, false);
                        if (now.Operation == "rebase")
                        {
                            await Git.RunAsync(repoPath, 60_000, "rebase", "--abort");
                            const string m = "Uzaktaki değişikliklerle çakıştı; rebase geri alındı. Commit'iniz yerelde duruyor ama push edilmedi. Bu repoyu elle birleştirin (VS Code / terminal).";
                            LogLines.Add($"  ✗ {repoName}: {m}");
                            Finish(m);
                            return;
                        }
                        var (problem, advice, _) = Git.ClassifyPullError(raw);
                        LogLines.Add($"  ✗ {repoName}: pull --rebase başarısız: {problem}");
                        Finish("pull --rebase başarısız: " + problem + (advice != "" ? "\n" + advice : ""));
                        return;
                    }
                    if (raw.Contains("autostash resulted in conflicts", StringComparison.OrdinalIgnoreCase))
                        LogLines.Add($"  ⚠ {repoName}: commit edilmeyen değişiklikleriniz geri yüklenirken çakıştı; değişiklikler 'git stash list' içinde güvende.");
                    LogLines.Add($"  ✓ {repoName}: uzaktaki commit'ler alındı (rebase)");
                }

                Progress("Push ediliyor…");
                var p = info.Upstream != ""
                    ? await Git.RunAsync(repoPath, 300_000, "push")
                    : await Git.RunAsync(repoPath, 300_000, "push", "-u", "origin", "HEAD");
                if (!p.Ok)
                {
                    var (problem, advice) = Git.ClassifyPushError(p.TimedOut ? "zaman aşımı" : p.Err + "\n" + p.Out);
                    LogLines.Add($"  ✗ {repoName}: push başarısız: {problem}");
                    if (advice != "") LogLines.Add($"      Öneri: {advice}");
                    Finish("Push başarısız: " + problem + (advice != "" ? "\n" + advice : ""));
                    return;
                }
                Pushed = true;
                LogLines.Add($"  ✓ {repoName}: push edildi");
            }
            keepOpen = false;
            DialogResult = DialogResult.OK;
            Close();
        }
        finally
        {
            if (keepOpen && !IsDisposed) SetUi(true);
        }
    }

    /// <summary>Commit yapıldıktan sonra bir şey ters giderse: kullanıcıya göster, pencereyi kapat.</summary>
    void Finish(string problem)
    {
        if (Committed)
        {
            MessageBox.Show(this, "Commit yapıldı ✓\n\nAncak: " + problem, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            DialogResult = DialogResult.OK;
            Close();
        }
        else Fail(problem);
    }
}
