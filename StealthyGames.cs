// Stealthy Games - the program players download to join the game.
// One window, no installer and no admin rights. It works only in %LOCALAPPDATA%\StealthyGames
// and puts one shortcut on the desktop.
//
// The website adds four short lines at the end of the file: which website it came from, where the
// game runs right now, and the player's own join code. That is why the file should not be shared.
//
// Unpack.cs opens the game archive after the download. Files.cs gets the game files and hands them to the game.
// Build it yourself with the compiler that is part of Windows: see build.txt

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("Stealthy Games")]
[assembly: AssemblyProduct("Stealthy Games")]
[assembly: AssemblyDescription("Joins the Stealthy Games server")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace StealthyGames
{
    /// <summary>Something went wrong in a way the player can understand.</summary>
    class PlayerError : Exception
    {
        public PlayerError(string text) : base(text) { }
    }

    /// <summary>The personal lines at the end of this file.</summary>
    class Ticket
    {
        public string Site, Host, Port, Code;
        const string Mark = "\nSTEALTHY-GAMES-TICKET-1\n";

        public static Ticket Read(string file)
        {
            string tail;
            using (var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var data = new byte[Math.Min(1024, f.Length)];
                f.Seek(-data.Length, SeekOrigin.End);
                int n = 0;
                while (n < data.Length)
                {
                    int got = f.Read(data, n, data.Length - n);
                    if (got <= 0) break;
                    n += got;
                }
                tail = Encoding.ASCII.GetString(data, 0, n);
            }
            int at = tail.LastIndexOf(Mark, StringComparison.Ordinal);
            if (at < 0) return null;
            string[] line = tail.Substring(at + Mark.Length).Split('\n');
            if (line.Length < 3) return null;
            Match site = Regex.Match(line[0], @"^https?://[A-Za-z0-9.\-]{1,120}(:[0-9]{1,5})?$");
            Match game = Regex.Match(line[1], @"^([A-Za-z0-9][A-Za-z0-9.\-]{0,94}):([0-9]{1,5})$");
            Match code = Regex.Match(line[2], @"^sg_[0-9a-f]{40}$");
            if (!site.Success || !game.Success || !code.Success) return null;
            return new Ticket { Site = line[0], Host = game.Groups[1].Value, Port = game.Groups[2].Value, Code = line[2] };
        }
    }

    /// <summary>Everything that happens on the PC, one step after the other.</summary>
    class Job
    {
        // Both downloads are checked against these fingerprints before anything is used.
        const string LauncherSha = "e597b00e9eba6cfa0a144db2b7ba4504e084274319a0583b3e21286883080100";
        const string ClientSha = "d0a5a4f28659c14cdfab411d143136ed4b653e46fc22e17d5044d1cf3082d486";

        // The 2021 client never gives memory back and closes after a few minutes. Three bytes repair that,
        // only in exactly the file we expect.
        const string GameSha = "e6226b565e79bd16edb8ff1f297f2278f512a30a24300b68038d12aa06757f71";
        const string GameFixedSha = "f50180208e8e2b90c9a657974376a18817c588d21c8d36ea13fd2b3d6af82a41";
        const long GameFixAt = 0x1115090;
        static readonly byte[] GameFix = { 0x55, 0x8B, 0xEC };

        static readonly string[,] Logos =
        {
            { "logo256", @"loading\robloxlogo.png" }, { "logo256", @"loading\robloxTilt.png" }, { "logo128", @"loading\robloxTiltRed.png" },
            { "logo24", @"UI\RobloxNameIcon.png" }, { "logo24", @"UI\TopBar\coloredlogo.png" }, { "logo48", @"UI\TopBar\coloredlogo@2x.png" },
            { "logo72", @"UI\TopBar\coloredlogo@3x.png" }, { "logowide", @"UI\LuaApp\graphic\Auth\logo_white_1x.png" }
        };

        readonly Ticket ticket;
        readonly string folder, launcher, client;
        GameFiles files;
        public Action<string, double> Say = delegate { };      // text, and how far it is (0..1, or -1 when nobody knows)
        public Action GameIsOpen = delegate { };
        public volatile bool Stop;
        Process running;

        public Job(Ticket t)
        {
            ticket = t;
            string local = Environment.GetEnvironmentVariable("LOCALAPPDATA");
            if (string.IsNullOrEmpty(local)) local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            folder = Path.Combine(local, "StealthyGames");
            launcher = Path.Combine(folder, "StealthyGames.exe");
            client = Path.Combine(folder, @"Roblox\v463\Player");
        }

        public void Run()
        {
            Directory.CreateDirectory(folder);
            GetLauncher();
            GetClient();
            RepairClient();
            PutLogos();
            KeepCopy();
            GetFiles();
            Play();
        }

        /// <summary>Pictures, shapes and sounds of the game. Without them the game still works, it only loads slower.</summary>
        void GetFiles()
        {
            files = null;
            Say("Looking for new game files", -1);
            var g = new GameFiles(ticket.Site, ticket.Code, Path.Combine(folder, "files"));
            g.Say = delegate(string t, double p) { Say(t, p); };
            g.Stopped = delegate { return Stop; };
            bool all = false;
            try { all = g.Get(); }
            catch (WebException) { g.Offline(); }                             // the website is off or this file is old: use what is here already
            catch (IOException) { g.Offline(); }
            catch (UnauthorizedAccessException) { }
            catch (InvalidDataException) { g.Offline(); }
            if (Stop) throw new PlayerError("Stopped.");
            if (g.Count > 0) files = g;
        }

        void GetLauncher()
        {
            string old = Path.Combine(folder, "sglauncher.exe");
            if (File.Exists(old) && !File.Exists(launcher)) File.Move(old, launcher);
            if (File.Exists(launcher) && Sha256(launcher) != LauncherSha) Remove(launcher);        // damaged, or not ours
            if (!File.Exists(launcher))
            {
                string part = Path.Combine(folder, "launcher.part");
                Download("/get/a", part, "Downloading the launcher", LauncherSha);
                File.Move(part, launcher);
            }
            try { File.SetAttributes(launcher, File.GetAttributes(launcher) | FileAttributes.Hidden); }
            catch (IOException) { }
        }

        static void Remove(string file)
        {
            try { File.Delete(file); }
            catch (IOException) { throw new PlayerError("Windows did not let an old file be replaced. Close the game if it is open, then try again."); }
            catch (UnauthorizedAccessException) { throw new PlayerError("Windows did not let an old file be replaced. Close the game if it is open, then try again."); }
        }

        void GetClient()
        {
            string ready = Path.Combine(client, "ready.txt"), game = Path.Combine(client, "RobloxPlayerBeta.exe");
            if (File.Exists(ready) && File.Exists(game)) return;
            foreach (string mark in new[] { "ready.txt", "fixed.txt", "logos.txt" })                 // something is missing: get all of it again
                if (File.Exists(Path.Combine(client, mark))) Remove(Path.Combine(client, mark));
            string part = Path.Combine(folder, "player.part");
            Download("/get/b", part, "Downloading the 2021 game", ClientSha);
            int shown = Environment.TickCount - 1000;
            try
            {
                SevenZip.Unpack(part, client, delegate(double far)
                {
                    if (Environment.TickCount - shown >= 100)
                    {
                        shown = Environment.TickCount;
                        Say("Unpacking the game", far);
                    }
                    return !Stop;
                });
                if (!File.Exists(game)) throw new PlayerError("The game file is gone right after it was unpacked. Your virus scanner probably took it away.");
                File.WriteAllText(ready, "ok");
                File.Delete(part);
            }
            catch (OperationCanceledException) { throw new PlayerError("Stopped."); }
            catch (IOException) { throw new PlayerError("The game could not be unpacked. Check that your disk is not full, then try again."); }
            catch (UnauthorizedAccessException) { throw new PlayerError("Windows did not let the game be unpacked. Close the game if it is open, then try again."); }
        }

        void Download(string path, string target, string text, string sha)
        {
            if (File.Exists(target) && Sha256(target) == sha) return;          // still here from the last try
            Say(text, 0);
            try
            {
                var ask = (HttpWebRequest)WebRequest.Create(ticket.Site + path);
                ask.UserAgent = "StealthyGames/1.0";
                ask.Timeout = 30000;
                ask.ReadWriteTimeout = 60000;
                using (WebResponse answer = ask.GetResponse())
                using (Stream from = answer.GetResponseStream())
                using (FileStream to = File.Create(target))
                {
                    long all = answer.ContentLength, done = 0;
                    var block = new byte[81920];
                    int n, shown = Environment.TickCount - 1000;
                    while ((n = from.Read(block, 0, block.Length)) > 0)
                    {
                        if (Stop) throw new PlayerError("Stopped.");
                        to.Write(block, 0, n);
                        done += n;
                        if (Environment.TickCount - shown < 100) continue;
                        shown = Environment.TickCount;
                        Say(text + (all > 0 ? string.Format(": {0} of {1} MB", done / 1048576, all / 1048576) : ""), all > 0 ? (double)done / all : -1);
                    }
                    if (all > 0 && done < all) throw new PlayerError("The download stopped halfway. Check your internet, then try again.");
                }
            }
            catch (WebException)
            {
                throw new PlayerError("The download did not work. The website may be offline, or this file is old. Download it again from the website.");
            }
            catch (IOException)
            {
                throw new PlayerError("The download stopped halfway. Check your internet and that your disk is not full, then try again.");
            }
            Say("Checking the download", -1);
            if (Sha256(target) == sha) return;
            File.Delete(target);
            throw new PlayerError("The download arrived damaged, so it was thrown away. Try again.");
        }

        static string Sha256(string file)
        {
            using (SHA256 h = SHA256.Create())
            using (FileStream f = File.OpenRead(file))
                return BitConverter.ToString(h.ComputeHash(f)).Replace("-", "").ToLowerInvariant();
        }

        void RepairClient()
        {
            string done = Path.Combine(client, "fixed.txt"), game = Path.Combine(client, "RobloxPlayerBeta.exe");
            if (File.Exists(done) || !File.Exists(game)) return;
            Say("Getting the game ready", -1);
            try
            {
                string sha = Sha256(game);
                if (sha == GameSha)
                {
                    using (var f = new FileStream(game, FileMode.Open, FileAccess.ReadWrite))
                    {
                        f.Position = GameFixAt;
                        f.Write(GameFix, 0, GameFix.Length);
                    }
                    sha = Sha256(game);
                }
                if (sha == GameFixedSha) File.WriteAllText(done, "ok");      // not the file we expect: left alone, it can still be played
            }
            catch (IOException) { }                                         // the game is open right now: next time
            catch (UnauthorizedAccessException) { }
        }

        void PutLogos()
        {
            string done = Path.Combine(client, "logos.txt"), textures = Path.Combine(client, @"Content\Textures");
            if (File.Exists(done) || !Directory.Exists(textures)) return;
            try
            {
                for (int i = 0; i < Logos.GetLength(0); i++)
                {
                    string target = Path.Combine(textures, Logos[i, 1]);
                    if (!Directory.Exists(Path.GetDirectoryName(target))) continue;
                    using (Stream from = Assembly.GetExecutingAssembly().GetManifestResourceStream(Logos[i, 0]))
                    using (FileStream to = File.Create(target))
                        from.CopyTo(to);
                }
                File.WriteAllText(done, "ok");
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        /// <summary>Keeps this file in the game folder and puts a shortcut to it on the desktop.</summary>
        void KeepCopy()
        {
            string me = Program.File, copy = Path.Combine(folder, "Stealthy Games.exe");
            try
            {
                if (!string.Equals(Path.GetFullPath(me), Path.GetFullPath(copy), StringComparison.OrdinalIgnoreCase)) File.Copy(me, copy, true);
                string mark = Path.Combine(folder, "shortcut.txt"), desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                if (desktop == "") return;
                string link = Path.Combine(desktop, "Stealthy Games.lnk");
                bool first = !File.Exists(mark), older = !first && File.ReadAllText(mark).Trim() != "2" && File.Exists(link);
                if (!first && !older) return;                               // a shortcut the player threw away stays away
                Shortcut.Make(link, copy, folder);
                File.WriteAllText(mark, "2");
            }
            catch (Exception) { }                                           // no shortcut is no reason not to play
        }

        /// <summary>The game program from our own folder, or null when it is not open.</summary>
        Process Game()
        {
            foreach (Process x in Process.GetProcessesByName("RobloxPlayerBeta"))
            {
                try { if (x.MainModule.FileName.StartsWith(client, StringComparison.OrdinalIgnoreCase)) return x; }
                catch (System.ComponentModel.Win32Exception) { }
                catch (InvalidOperationException) { }
            }
            return null;
        }

        void Play()
        {
            if (Game() != null) throw new PlayerError("The game is still open on this PC. Close it first, then press Try again.");
            Say("Joining Stealthy Games. This can take half a minute.", -1);
            Helper helper = files == null ? null : new Helper(files, ticket.Host, int.Parse(ticket.Port));
            if (helper != null && !helper.Start()) helper = null;
            try
            {
                if (Open(helper == null ? "-h " + ticket.Host + " -p " + ticket.Port : "-rh " + ticket.Host + " -rp " + ticket.Port + " -wh 127.0.0.1 -wp " + helper.Port)) return;
            }
            finally { if (helper != null) helper.Stop(); }
            if (helper != null && !Stop && Open("-h " + ticket.Host + " -p " + ticket.Port)) return;      // once more, the plain way
            throw new PlayerError("Could not connect to Stealthy Games. The game may be offline right now. Try again later, or download this file again from the website.");
        }

        /// <summary>Starts the launcher and waits until the game is closed. False: the game never opened.</summary>
        bool Open(string where)
        {
            var p = new ProcessStartInfo(launcher, "player " + where + " -u " + ticket.Code + " --skip_download")
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = folder,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            p.EnvironmentVariables.Remove("ROBLOSECURITY");
            // The launcher and the game get folders of their own inside our folder, instead of the ones of the Windows user.
            Place(p, "USERPROFILE", "");
            Place(p, "LOCALAPPDATA", @"AppData\Local");
            Place(p, "APPDATA", @"AppData\Roaming");
            Place(p, "TEMP", "Temp");
            Place(p, "TMP", "Temp");
            foreach (string left in Directory.GetDirectories(Path.Combine(folder, @"home\Temp"), "_MEI*"))      // what the launcher left behind when it was stopped
                try { Directory.Delete(left, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            var log = new StringBuilder();
            DataReceivedEventHandler keep = delegate(object s, DataReceivedEventArgs a)
            {
                if (a.Data == null) return;
                lock (log) if (log.Length < 200000) log.AppendLine(a.Data);
            };
            bool open = false;
            int gone = 0;
            using (Process run = Process.Start(p))
            {
                running = run;
                run.OutputDataReceived += keep;
                run.ErrorDataReceived += keep;
                run.BeginOutputReadLine();
                run.BeginErrorReadLine();
                run.StandardInput.Close();
                while (!run.WaitForExit(700))
                {
                    Process game = Game();
                    if (!open)
                    {
                        if (game == null || game.MainWindowHandle == IntPtr.Zero) continue;
                        open = true;
                        GameIsOpen();
                    }
                    gone = game == null ? gone + 1 : 0;
                    if (gone > 15) { Cancel(); break; }                     // the game was closed ten seconds ago: nothing left to do
                }
                running = null;
                SaveLog(log);
                return Stop || open;
            }
        }

        void Place(ProcessStartInfo p, string name, string inside)
        {
            string path = Path.Combine(Path.Combine(folder, "home"), inside);
            Directory.CreateDirectory(path);
            p.EnvironmentVariables[name] = path;
        }

        void SaveLog(StringBuilder log)
        {
            var hide = new Regex("r[f-f]d|fre.dom|windows8.", RegexOptions.IgnoreCase);
            var text = new StringBuilder();
            lock (log)
                foreach (string line in log.ToString().Split('\n'))
                    if (!hide.IsMatch(line)) text.AppendLine(line.TrimEnd('\r').Replace(ticket.Code, "(your code)"));
            try { File.WriteAllText(Path.Combine(folder, "join_log.txt"), text.ToString()); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        /// <summary>The window was closed while the game was still being opened.</summary>
        public void Cancel()
        {
            Stop = true;
            Process first = running;
            if (first == null) return;
            int id = 0;
            try { id = first.Id; }
            catch (InvalidOperationException) { }
            // The launcher runs as two processes and the second one opens the game. So the second one ends first; then the first one tidies up and ends by itself.
            bool two = EndSecond(id);
            try { if (!two || !first.WaitForExit(3000)) End(first); }
            catch (SystemException) { }                                     // it ended by itself in between
            for (int i = 0; i < 12; i++)                                    // something that was being started at this very moment
            {
                bool more = EndSecond(id);
                Process game = Game();
                if (game != null) { End(game); more = true; }
                if (!more && i > 4) break;
                Thread.Sleep(60);
            }
        }

        bool EndSecond(int first)
        {
            bool any = false;
            foreach (Process x in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(launcher)))
            {
                try { if (x.Id != first && string.Equals(x.MainModule.FileName, launcher, StringComparison.OrdinalIgnoreCase)) { End(x); any = true; } }
                catch (System.ComponentModel.Win32Exception) { }
                catch (InvalidOperationException) { }
            }
            return any;
        }

        static void End(Process p)
        {
            try { if (!p.HasExited) p.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }
    }

    /// <summary>Makes a Windows shortcut (.lnk).</summary>
    static class Shortcut
    {
        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        class ShellLink { }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
        interface IShellLink
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int size, IntPtr data, uint flags);
            void GetIDList(out IntPtr list);
            void SetIDList(IntPtr list);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder text, int size);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string text);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int size);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int size);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
            void GetHotkey(out short key);
            void SetHotkey(short key);
            void GetShowCmd(out int show);
            void SetShowCmd(int show);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder icon, int size, out int index);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string icon, int index);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
            void Resolve(IntPtr window, uint flags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
        }

        public static void Make(string link, string target, string folder)
        {
            var shell = (IShellLink)new ShellLink();
            shell.SetPath(target);
            shell.SetWorkingDirectory(folder);
            shell.SetIconLocation(target, 0);
            shell.SetDescription("Play Stealthy Games");
            ((IPersistFile)shell).Save(link, true);
            Marshal.ReleaseComObject(shell);
        }
    }

    /// <summary>The window: the ninja, one line of text and a bar.</summary>
    class Window : Form
    {
        static readonly Color Back = Color.FromArgb(5, 31, 15), Mint = Color.FromArgb(98, 230, 160), Soft = Color.FromArgb(163, 203, 178), Line = Color.FromArgb(31, 107, 64);
        readonly Label title = new Label(), text = new Label();
        readonly Button button = new Button();
        readonly System.Windows.Forms.Timer clock = new System.Windows.Forms.Timer();
        readonly Image ninja;
        readonly Ticket ticket;
        Job job;
        double part = -1;
        int step;
        bool done;

        public Window(Ticket t)
        {
            ticket = t;
            SuspendLayout();                                                // everything grows together on screens with 125 % or more
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            Text = "Stealthy Games";
            BackColor = Back;
            ForeColor = Color.White;
            ClientSize = new Size(560, 210);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            DoubleBuffered = true;
            try { Icon = Icon.ExtractAssociatedIcon(Program.File); }
            catch (Exception) { }                                           // started from a network folder: no little picture then
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("logo256")) ninja = new Bitmap(s);

            title.Text = "Stealthy Games";
            title.Font = new Font("Bahnschrift", 21, FontStyle.Bold);
            title.SetBounds(196, 26, 350, 42);
            text.Font = new Font("Segoe UI", 10.5f);
            text.ForeColor = Soft;
            text.SetBounds(198, 72, 344, 64);
            button.Text = "Try again";
            button.Font = new Font("Segoe UI", 10.5f, FontStyle.Bold);
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = 0;
            button.BackColor = Mint;
            button.ForeColor = Color.FromArgb(2, 36, 15);
            button.SetBounds(198, 148, 130, 38);
            button.Visible = false;
            button.Click += delegate { if (ticket == null) Close(); else Begin(); };
            Controls.Add(title);
            Controls.Add(text);
            Controls.Add(button);
            ResumeLayout(false);
            clock.Interval = 40;
            clock.Tick += delegate { step++; Invalidate(BarArea()); };
            Shown += delegate { if (ticket == null) Problem("This file has no player in it. Log in on the Stealthy Games website and download it there."); else Begin(); };
            FormClosing += delegate { Hide(); if (job != null && !done) job.Cancel(); };
        }

        Rectangle BarArea()
        {
            float s = ClientSize.Width / 560f;
            return new Rectangle((int)(200 * s), (int)(156 * s), (int)(330 * s), (int)(10 * s));
        }

        protected override void OnPaint(PaintEventArgs a)
        {
            base.OnPaint(a);
            Graphics g = a.Graphics;
            float s = ClientSize.Width / 560f;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(ninja, 20 * s, 25 * s, 160 * s, 160 * s);
            if (button.Visible) return;
            Rectangle bar = BarArea();
            using (var b = new SolidBrush(Line)) g.FillRectangle(b, bar);
            using (var b = new SolidBrush(Mint))
            {
                if (part >= 0) { g.FillRectangle(b, bar.X, bar.Y, (int)(bar.Width * Math.Min(1, part)), bar.Height); return; }
                int wide = bar.Width / 4, x = step * bar.Width / 40 % (bar.Width + wide) - wide;      // nobody knows how long: a light that runs along
                g.SetClip(bar);
                g.FillRectangle(b, bar.X + x, bar.Y, wide, bar.Height);
            }
        }

        void Begin()
        {
            button.Visible = false;
            text.ForeColor = Soft;
            part = -1;
            clock.Start();
            job = new Job(ticket);
            job.Say = delegate(string t, double p) { Later(delegate { text.Text = t; part = p; Invalidate(BarArea()); }); };
            job.GameIsOpen = delegate { Later(Hide); };
            var work = new Thread(delegate()
            {
                try
                {
                    job.Run();
                    done = true;
                    Later(Close);
                }
                catch (PlayerError ex) { Later(delegate { Problem(ex.Message); }); }
                catch (Exception ex) { Later(delegate { Problem("Something went wrong: " + ex.Message); }); }
            });
            work.IsBackground = true;
            work.Start();
        }

        void Problem(string why)
        {
            clock.Stop();
            text.ForeColor = Color.FromArgb(255, 199, 74);
            text.Text = why;
            button.Text = ticket == null ? "Close" : "Try again";
            button.Visible = true;
            Invalidate();
        }

        void Later(MethodInvoker what)
        {
            try { if (IsHandleCreated && !IsDisposed) BeginInvoke(what); }
            catch (InvalidOperationException) { }
        }
    }

    static class Program
    {
        /// <summary>Where this program is.</summary>
        public static readonly string File = Assembly.GetExecutingAssembly().Location;

        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;      // TLS 1.2, for older versions of .NET
            bool first;
            using (new Mutex(true, "StealthyGamesJoin", out first))
            {
                if (first) Application.Run(new Window(Ticket.Read(File)));
                else MessageBox.Show("Stealthy Games is already open on this PC.", "Stealthy Games", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }
    }
}
