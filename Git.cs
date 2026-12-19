using System.Diagnostics;
using System.Text;

namespace GitKontrol;

record GitResult(int Code, string Out, string Err, bool TimedOut)
{
    public bool Ok => Code == 0 && !TimedOut;
    public string Message => TimedOut ? "zaman aşımı" : (string.IsNullOrWhiteSpace(Err) ? Out : Err).Trim();
}

record StatusEntry(char X, char Y, string Path, string? Orig = null);

static class Git
{
    public static Task<GitResult> RunAsync(string dir, int timeoutMs, params string[] args) => RunCoreAsync(dir, timeoutMs, null, args);

    /// <summary>git'i standart girdiye metin vererek çalıştırır (ör. --pathspec-from-file=-).</summary>
    public static Task<GitResult> RunWithInputAsync(string dir, int timeoutMs, string input, params string[] args) => RunCoreAsync(dir, timeoutMs, input, args);

    static async Task<GitResult> RunCoreAsync(string dir, int timeoutMs, string? input, string[] args)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = dir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = input != null,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (input != null) psi.StandardInputEncoding = new UTF8Encoding(false); // BOM ilk dosya adını bozmasın
        // Kullanıcıdan şifre/oturum isteyip donmasın
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.Environment["GCM_INTERACTIVE"] = "never";
        // Hata mesajlarını güvenle tanıyabilmek için git'in kendi mesajları İngilizce gelsin
        psi.Environment["LANGUAGE"] = "en";
        foreach (var a in new[] { "--literal-pathspecs", "-c", "core.quotepath=false", "-c", "color.ui=false" }) psi.ArgumentList.Add(a);
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var p = new Process { StartInfo = psi };
        try { p.Start(); }
        catch (Exception ex) { return new GitResult(-1, "", "git çalıştırılamadı: " + ex.Message, false); }

        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        if (input != null)
        {
            try { await p.StandardInput.WriteAsync(input).ConfigureAwait(false); p.StandardInput.Close(); } catch { }
        }
        using var cts = new CancellationTokenSource(timeoutMs);
        try
        {
            await p.WaitForExitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch { }
            return new GitResult(-1, "", "", true);
        }
        return new GitResult(p.ExitCode, await outTask.ConfigureAwait(false), await errTask.ConfigureAwait(false), false);
    }

    public static Task<GitResult> RunAsync(string dir, params string[] args) => RunAsync(dir, 30_000, args);

    /// <summary>NUL ile ayrılmış çıktıyı (-z) listeye çevirir.</summary>
    public static List<string> Split0(string s) => s.Split('\0', StringSplitOptions.RemoveEmptyEntries).ToList();

    /// <summary>git status --porcelain=v1 -z çıktısını çözer.</summary>
    public static List<StatusEntry> ParseStatusZ(string s)
    {
        var list = new List<StatusEntry>();
        var parts = s.Split('\0');
        for (int i = 0; i < parts.Length; i++)
        {
            var p = parts[i];
            if (p.Length < 4) continue;
            // ad değişikliğinde eski ad ayrı bir parça olarak gelir
            string? orig = p[0] is 'R' or 'C' && i + 1 < parts.Length ? parts[++i] : null;
            list.Add(new StatusEntry(p[0], p[1], p[3..], orig));
        }
        return list;
    }

    public static bool IsUnmerged(char x, char y) =>
        (x, y) is ('D', 'D') or ('A', 'U') or ('U', 'D') or ('U', 'A') or ('D', 'U') or ('A', 'A') or ('U', 'U');

    static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", "venv", "env", "build", "dist", "bin", "obj", "target", "Pods",
        "__pycache__", "packages", "vendor", "out",
    };

    /// <summary>Kök altındaki tüm git depolarını bulur (iç içe olanlar dahil).</summary>
    public static List<string> FindRepos(string root, int maxDepth = 6)
    {
        var result = new List<string>();
        void Walk(string dir, int depth)
        {
            var gitPath = Path.Combine(dir, ".git");
            if (Directory.Exists(gitPath) || File.Exists(gitPath)) result.Add(dir);
            if (depth >= maxDepth) return;
            IEnumerable<string> subs;
            try { subs = Directory.EnumerateDirectories(dir).ToList(); } catch { return; }
            foreach (var s in subs)
            {
                var name = Path.GetFileName(s);
                if (name.StartsWith('.') || SkipDirs.Contains(name)) continue;
                try
                {
                    // Kısayol/junction klasörlerini atla: aynı repo iki kez çıkmasın, döngü olmasın
                    if (new DirectoryInfo(s).Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                }
                catch { continue; }
                Walk(s, depth + 1);
            }
        }
        Walk(root, 0);
        result.Sort(StringComparer.OrdinalIgnoreCase);
        return result;
    }

    /// <summary>Başarısız bir pull çıktısını anlaşılır bir sebebe ve ilgili dosyalara çevirir.</summary>
    public static (string Problem, string Advice, List<string> Files) ClassifyPullError(string output)
    {
        bool Has(string s) => output.Contains(s, StringComparison.OrdinalIgnoreCase);
        var files = output.Replace("\r", "").Split('\n')
            .Where(l => l.StartsWith('\t'))
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .ToList();
        foreach (var l in output.Replace("\r", "").Split('\n'))
        {
            const string marker = "Merge conflict in ";
            var i = l.IndexOf(marker, StringComparison.Ordinal);
            if (i >= 0) files.Add(l[(i + marker.Length)..].Trim());
        }

        if (Has("local changes to the following files would be overwritten"))
            return ("Yerel değişiklikler pull ile çakışıyor", "Bu dosyalardaki değişiklikleri commit edin ya da stash'leyin (git stash), sonra tekrar pull edin.", files);
        if (Has("untracked working tree files would be overwritten"))
            return ("Takip edilmeyen dosyalar uzaktakilerle aynı adda", "Bu dosyaları taşıyın/silin ya da commit edin, sonra tekrar pull edin.", files);
        if (Has("Not possible to fast-forward") || Has("diverging branches") || Has("divergent branches"))
            return ("Dallar ayrışmış: fast-forward olmuyor", "Hem yerelde hem uzakta yeni commit var. 'git pull --rebase' ya da 'git pull --no-rebase' (merge) ile elle birleştirin.", files);
        if (Has("unmerged files") || Has("MERGE_HEAD exists") || Has("unfinished merge") || Has("rebase in progress") || Has("not concluded your merge"))
            return ("Yarım kalmış merge/rebase var", "Önce mevcut işlemi bitirin (çakışmaları çözüp commit) ya da iptal edin (git merge --abort / git rebase --abort).", files);
        if (Has("CONFLICT"))
            return ("Çakışma oluştu", "Çakışan dosyaları düzenleyip 'git add' + 'git commit' yapın.", files);
        if (Has("Authentication failed") || Has("could not read Username") || Has("terminal prompts disabled") || Has("Permission denied") || Has("error: 403"))
            return ("Kimlik doğrulama gerekli", "Bu repoda bir kez terminalden 'git pull' yapıp oturum açın; sonra burada çalışır.", files);
        if (Has("Could not resolve host") || Has("unable to access") || Has("Connection timed out") || Has("Connection refused") || Has("zaman aşımı"))
            return ("Bağlantı hatası", "İnternet bağlantısını ve uzak adresi kontrol edin.", files);
        if (Has("no tracking information") || Has("There is no tracking"))
            return ("Uzak dal ayarlı değil", "git branch --set-upstream-to=origin/<dal> ile uzak dalı ayarlayın.", files);
        return ("Pull başarısız: " + RepoInfo.FirstLine(output), "", files);
    }

    public static (string Problem, string Advice) ClassifyPushError(string output)
    {
        bool Has(string s) => output.Contains(s, StringComparison.OrdinalIgnoreCase);
        if (Has("rejected") && (Has("fetch first") || Has("non-fast-forward") || Has("stale info")))
            return ("Uzakta sizde olmayan commit'ler var", "Önce pull edin (commit penceresinde 'pull --rebase' seçeneği de var), sonra tekrar push edin.");
        if (Has("exceeds GitHub's file size limit") || Has("large files detected") || Has("this exceeds"))
            return ("Dosya çok büyük (GitHub 100 MB sınırı)", "Büyük dosyayı commit'ten çıkarın ya da Git LFS kullanın.");
        if (Has("push protection") || Has("GH013") || Has("secret scanning"))
            return ("GitHub commit'te gizli anahtar/token buldu, push engellendi", "Anahtarı dosyadan çıkarıp commit'i düzeltin; anahtarı iptal edip yenisini oluşturun.");
        if (Has("protected branch") || Has("GH006"))
            return ("Dal korumalı, doğrudan push'a izin yok", "Ayrı bir dala push edip pull request açın.");
        if (Has("Authentication failed") || Has("could not read Username") || Has("terminal prompts disabled") || Has("Permission denied") || Has("error: 403"))
            return ("Kimlik doğrulama gerekli", "Bu repoda bir kez terminalden 'git push' yapıp oturum açın; sonra burada çalışır.");
        if (Has("does not appear to be a git repository") || Has("No configured push destination") || Has("No such remote"))
            return ("Uzak repo tanımlı değil", "git remote add origin <adres> ile uzak repoyu ekleyin.");
        if (Has("Could not resolve host") || Has("unable to access") || Has("Connection timed out") || Has("Connection refused") || Has("zaman aşımı"))
            return ("Bağlantı hatası", "İnternet bağlantısını ve uzak adresi kontrol edin.");
        if (Has("pre-push") || Has("hook"))
            return ("pre-push kontrolü başarısız: " + RepoInfo.FirstLine(output), "");
        return ("Push başarısız: " + RepoInfo.FirstLine(output), "");
    }

    public static string ClassifyCommitError(string output)
    {
        bool Has(string s) => output.Contains(s, StringComparison.OrdinalIgnoreCase);
        if (Has("Please tell me who you are") || Has("unable to auto-detect email") || Has("empty ident"))
            return "Git kullanıcı adı/e-postası ayarlı değil. Terminalde: git config --global user.name \"Adınız\" ve git config --global user.email \"e-postanız\"";
        if (Has("partial commit during a merge"))
            return "Merge sırasında tüm dosyalar birlikte commit edilmeli.";
        if (Has("nothing to commit") || Has("no changes added"))
            return "Commit edilecek değişiklik yok.";
        if (Has("pre-commit") || Has("hook"))
            return "pre-commit kontrolü başarısız: " + RepoInfo.FirstLine(output);
        return RepoInfo.FirstLine(output);
    }
}

enum RepoState { Unknown, UpToDate, Behind, Ahead, Diverged, NoUpstream, Detached, Conflict, Error }

class RepoInfo
{
    public required string Path { get; init; }
    public required string Name { get; init; }
    public string Branch = "";
    public string Upstream = "";
    public int Ahead, Behind;
    public List<StatusEntry> Changes = new();
    public List<string> ConflictFiles = new();   // şu an merge edilmemiş (çakışmalı) dosyalar
    public List<string> RiskFiles = new();       // hem yerelde değişmiş hem uzakta değişmiş dosyalar
    public string Operation = "";                // yarım kalmış merge / rebase / cherry-pick
    public RepoState State = RepoState.Unknown;
    public string Error = "";

    // Son pull denemesinin sonucu (arayüz doldurur)
    public string PullProblem = "", PullAdvice = "", PullRaw = "";
    public List<string> PullFiles = new();

    public int Dirty => Changes.Count;
    public bool NeedsPull => State == RepoState.Behind;

    public string StateText => State switch
    {
        RepoState.UpToDate => "Güncel",
        RepoState.Behind => "Pull gerekli",
        RepoState.Ahead => "Push bekliyor",
        RepoState.Diverged => "Ayrışmış (yerel + uzak commit)",
        RepoState.NoUpstream => "Uzak dal yok",
        RepoState.Detached => "Dal yok (detached)",
        RepoState.Conflict => "Çakışma var",
        RepoState.Error => "Hata: " + Error,
        _ => "…",
    };

    /// <summary>Listede "Sorun" sütununda gösterilen kısa açıklama.</summary>
    public string ProblemText
    {
        get
        {
            if (Operation != "") return $"Yarım kalmış {Operation}" + (ConflictFiles.Count > 0 ? $", {ConflictFiles.Count} çakışan dosya" : "");
            if (ConflictFiles.Count > 0) return $"{ConflictFiles.Count} çakışan dosya (merge edilmemiş)";
            if (PullProblem != "") return PullProblem + (PullFiles.Count > 0 ? $" ({PullFiles.Count} dosya)" : "");
            if (RiskFiles.Count > 0) return $"Çakışma riski: {RiskFiles.Count} dosya hem yerelde hem uzakta değişmiş";
            if (State == RepoState.Diverged) return "Fast-forward olmaz, elle merge/rebase gerekir";
            return "";
        }
    }

    public bool HasProblem => ProblemText != "" || State == RepoState.Error;

    public static async Task<RepoInfo> CheckAsync(string path, string name, bool fetch)
    {
        var r = new RepoInfo { Path = path, Name = name };

        var st = await Git.RunAsync(path, 60_000, "status", "--porcelain=v1", "-z").ConfigureAwait(false);
        if (!st.Ok) { r.State = RepoState.Error; r.Error = FirstLine(st.Message); return r; }
        r.Changes = Git.ParseStatusZ(st.Out);
        r.ConflictFiles = r.Changes.Where(c => Git.IsUnmerged(c.X, c.Y)).Select(c => c.Path).ToList();

        var gd = await Git.RunAsync(path, "rev-parse", "--git-dir").ConfigureAwait(false);
        if (gd.Ok)
        {
            var gitDir = gd.Out.Trim().Replace('/', '\\');
            if (!System.IO.Path.IsPathRooted(gitDir)) gitDir = System.IO.Path.Combine(path, gitDir);
            if (File.Exists(System.IO.Path.Combine(gitDir, "MERGE_HEAD"))) r.Operation = "merge";
            else if (Directory.Exists(System.IO.Path.Combine(gitDir, "rebase-merge")) || Directory.Exists(System.IO.Path.Combine(gitDir, "rebase-apply"))) r.Operation = "rebase";
            else if (File.Exists(System.IO.Path.Combine(gitDir, "CHERRY_PICK_HEAD"))) r.Operation = "cherry-pick";
            else if (File.Exists(System.IO.Path.Combine(gitDir, "REVERT_HEAD"))) r.Operation = "revert";
        }

        var b = await Git.RunAsync(path, "rev-parse", "--abbrev-ref", "HEAD").ConfigureAwait(false);
        r.Branch = b.Ok ? b.Out.Trim() : "";
        if (r.Branch == "HEAD") r.State = RepoState.Detached;

        if (r.State != RepoState.Detached)
        {
            var u = await Git.RunAsync(path, "rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{u}").ConfigureAwait(false);
            if (!u.Ok) r.State = RepoState.NoUpstream;
            else
            {
                r.Upstream = u.Out.Trim();
                if (fetch)
                {
                    var remote = r.Upstream.Split('/')[0];
                    var f = await Git.RunAsync(path, 90_000, "fetch", "--prune", remote).ConfigureAwait(false);
                    if (!f.Ok) { r.State = RepoState.Error; r.Error = "fetch: " + FirstLine(f.Message); }
                }

                var c = await Git.RunAsync(path, "rev-list", "--left-right", "--count", "HEAD...@{u}").ConfigureAwait(false);
                if (!c.Ok) { r.State = RepoState.Error; r.Error = FirstLine(c.Message); }
                else
                {
                    var parts = c.Out.Split(new[] { '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    r.Ahead = int.Parse(parts[0]);
                    r.Behind = int.Parse(parts[1]);
                    if (r.State != RepoState.Error)
                        r.State = (r.Ahead, r.Behind) switch
                        {
                            (0, 0) => RepoState.UpToDate,
                            (0, _) => RepoState.Behind,
                            (_, 0) => RepoState.Ahead,
                            _ => RepoState.Diverged,
                        };

                    // Pull'dan önce çakışma riski: uzakta değişen dosyalar ∩ yerelde commit edilmemiş dosyalar
                    if (r.Behind > 0 && r.Changes.Count > 0)
                    {
                        var d = await Git.RunAsync(path, "diff", "--name-only", "-z", "HEAD...@{u}").ConfigureAwait(false);
                        var remoteChanged = Git.Split0(d.Out);
                        r.RiskFiles = remoteChanged.Where(f => r.Changes.Any(ch =>
                                f.Equals(ch.Path, StringComparison.OrdinalIgnoreCase) ||
                                (ch.Path.EndsWith('/') && f.StartsWith(ch.Path, StringComparison.OrdinalIgnoreCase))))
                            .ToList();
                    }
                }
            }
        }

        if (r.Operation != "" || r.ConflictFiles.Count > 0) r.State = RepoState.Conflict;
        return r;
    }

    public static string FirstLine(string s)
    {
        var line = s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .FirstOrDefault(l => !l.StartsWith("hint:")) ?? s;
        return line.Length > 160 ? line[..160] + "…" : line;
    }
}
