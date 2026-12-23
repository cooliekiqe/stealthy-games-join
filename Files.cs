// The game files (pictures, shapes, animations and sounds), so that joining does not have to wait for them.
//
// GameFiles gets them from the website once, in pieces, and checks every piece. When the game changes, only the
// pieces that changed are downloaded again.
// Helper hands them to the game: the game asks this program, on this PC only (127.0.0.1), and gets the file at once.
// Everything that is not in the pieces is passed on to the game server, unchanged.
// When any of this does not work, the game is started without it and gets the files from the server, just slower.

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace StealthyGames
{
    class GameFiles
    {
        struct Spot { public string File; public long At; public int Size; }

        readonly string site, code, folder;
        readonly Dictionary<string, Spot> spots = new Dictionary<string, Spot>(StringComparer.OrdinalIgnoreCase);
        public Action<string, double> Say = delegate { };
        public Func<bool> Stopped = delegate { return false; };
        public int Count { get { return spots.Count; } }

        public GameFiles(string website, string joinCode, string into) { site = website; code = joinCode; folder = into; }

        class Piece { public string Name, Sha; public long Packed, Size; }

        /// <summary>Gets what is missing or has changed. False: the player closed the window.</summary>
        public bool Get()
        {
            Directory.CreateDirectory(folder);
            var pieces = new List<Piece>();
            using (WebResponse answer = Ask("/get/files"))
            using (var r = new StreamReader(answer.GetResponseStream(), Encoding.ASCII))
            {
                string line;
                while ((line = r.ReadLine()) != null && pieces.Count < 2000)
                {
                    Match m = Regex.Match(line, @"^(f[0-9]{2,3}_[0-9a-f]{12}) ([0-9]{1,10}) ([0-9]{1,10}) ([0-9a-f]{64})$");
                    if (m.Success) pieces.Add(new Piece { Name = m.Groups[1].Value, Packed = long.Parse(m.Groups[2].Value), Size = long.Parse(m.Groups[3].Value), Sha = m.Groups[4].Value });
                }
            }
            var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long all = 0, done = 0;
            var missing = new List<Piece>();
            foreach (Piece p in pieces)
            {
                keep.Add(p.Name + ".bin");
                var f = new FileInfo(Path.Combine(folder, p.Name + ".bin"));
                if (f.Exists && f.Length == p.Size) continue;
                missing.Add(p);
                all += p.Packed;
            }
            foreach (Piece p in missing)
            {
                for (int again = 0; ; again++)
                {
                    try { if (!GetPiece(p, done, all)) return false; break; }
                    catch (Exception) { if (again >= 2) throw; Thread.Sleep(1500); }
                }
                done += p.Packed;
            }
            if (pieces.Count > 0)
                foreach (string old in Directory.GetFiles(folder))             // only pieces of an older version of the game
                    if (!keep.Contains(Path.GetFileName(old))) try { File.Delete(old); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            foreach (Piece p in pieces) Look(Path.Combine(folder, p.Name + ".bin"));
            return true;
        }

        /// <summary>The website does not answer: use the pieces that are here from last time.</summary>
        public void Offline()
        {
            try { foreach (string f in Directory.GetFiles(folder, "f*.bin")) Look(f); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        WebResponse Ask(string path)
        {
            var ask = (HttpWebRequest)WebRequest.Create(site + path);
            ask.UserAgent = "StealthyGames/1.0";
            ask.Headers["X-Join-Code"] = code;
            ask.Timeout = 30000;
            ask.ReadWriteTimeout = 60000;
            return ask.GetResponse();
        }

        bool GetPiece(Piece p, long before, long all)
        {
            string part = Path.Combine(folder, p.Name + ".part"), ready = Path.Combine(folder, p.Name + ".bin");
            using (WebResponse answer = Ask("/get/files/" + p.Name))
            using (Stream web = answer.GetResponseStream())
            using (var packed = new MemoryStream((int)Math.Min(p.Packed, 64 << 20)))
            {
                var block = new byte[81920];
                int n;
                while ((n = web.Read(block, 0, block.Length)) > 0)
                {
                    if (Stopped()) return false;
                    packed.Write(block, 0, n);
                    if (packed.Length > p.Packed) throw new IOException("too long");
                    long now = before + packed.Length;
                    Say(string.Format("Getting the game files: {0} of {1} MB", now / 1048576, Math.Max(1, all / 1048576)), all > 0 ? (double)now / all : -1);
                }
                if (packed.Length != p.Packed) throw new IOException("stopped halfway");
                packed.Position = 0;
                using (SHA256 h = SHA256.Create())
                    if (BitConverter.ToString(h.ComputeHash(packed)).Replace("-", "").ToLowerInvariant() != p.Sha) throw new IOException("damaged");
                packed.Position = 0;
                using (var open = new DeflateStream(packed, CompressionMode.Decompress))
                using (FileStream to = File.Create(part))
                {
                    long wrote = 0;
                    while ((n = open.Read(block, 0, block.Length)) > 0)
                    {
                        wrote += n;
                        if (wrote > p.Size) throw new IOException("too big");
                        to.Write(block, 0, n);
                    }
                    if (wrote != p.Size) throw new IOException("wrong size");
                }
            }
            if (File.Exists(ready)) File.Delete(ready);
            File.Move(part, ready);
            return true;
        }

        /// <summary>Remembers where every file sits in a piece: length of its name (1 byte), name, size (4 bytes), the file itself. Size 0: nobody has this file.</summary>
        void Look(string file)
        {
            using (var r = new BinaryReader(File.OpenRead(file)))
            {
                long at = 0, end = r.BaseStream.Length;
                while (at + 6 <= end)
                {
                    r.BaseStream.Position = at;
                    int n = r.ReadByte();
                    if (at + 5 + n > end) return;
                    string id = Encoding.ASCII.GetString(r.ReadBytes(n));
                    int size = r.ReadInt32();
                    if (size < 0 || at + 5 + n + size > end) return;
                    spots[id] = new Spot { File = file, At = at + 5 + n, Size = size };
                    at += 5 + n + size;
                }
            }
        }

        public byte[] Read(string id)
        {
            Spot s;
            if (!spots.TryGetValue(id, out s)) return null;
            try
            {
                using (var f = new FileStream(s.File, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var data = new byte[s.Size];
                    f.Position = s.At;
                    int n = 0;
                    while (n < data.Length)
                    {
                        int got = f.Read(data, n, data.Length - n);
                        if (got <= 0) return null;
                        n += got;
                    }
                    return data;
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }
    }

    class Helper
    {
        static readonly Regex Asset = new Regex(@"^GET /(?:v1/)?asset/?\?id=([0-9]{1,18}|rbxmtl-[a-z0-9-]{1,60}\.dds)(?:&serverplaceid=[0-9]+)? HTTP/1\.[01]\r\n", RegexOptions.IgnoreCase);
        static readonly Regex Length = new Regex(@"\r\ncontent-length: *([0-9]{1,9}) *\r\n", RegexOptions.IgnoreCase);
        static readonly Regex Closing = new Regex(@"\r\nconnection: *close *\r\n", RegexOptions.IgnoreCase);

        readonly GameFiles files;
        readonly string host;
        readonly int port;
        TcpListener ear;
        X509Certificate2 paper;
        public int Port, FromHere, PassedOn;
        public Action<string, int> Passed = null;                                     // for tests: what was passed on, and how long it took

        public Helper(GameFiles f, string gameHost, int gamePort) { files = f; host = gameHost; port = gamePort; }

        /// <summary>False: not possible on this PC (for example an old Windows). The game then works without it.</summary>
        public bool Start()
        {
            try
            {
                paper = MakePaper();
                for (int p = 28463; p < 28473 && ear == null; p++)
                {
                    var t = new TcpListener(IPAddress.Loopback, p);
                    try { t.Start(200); ear = t; Port = p; }
                    catch (SocketException) { }
                }
                if (ear == null) return false;
                var listen = new Thread(Listen);
                listen.IsBackground = true;
                listen.Start();
                return true;
            }
            catch (Exception) { return false; }
        }

        // A certificate only for this PC and only for this one time. The game wants one, also on 127.0.0.1.
        static X509Certificate2 MakePaper()
        {
            using (var key = new RSACng(2048))
            {
                var ask = new CertificateRequest("CN=127.0.0.1", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                var names = new SubjectAlternativeNameBuilder();
                names.AddIpAddress(IPAddress.Loopback);
                names.AddDnsName("localhost");
                ask.CertificateExtensions.Add(names.Build());
                using (X509Certificate2 made = ask.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(30)))
                    return new X509Certificate2(made.Export(X509ContentType.Pfx, "x"), "x");
            }
        }

        public void Stop()
        {
            try { if (ear != null) ear.Stop(); }
            catch (SocketException) { }
        }

        void Listen()
        {
            while (true)
            {
                TcpClient c;
                try { c = ear.AcceptTcpClient(); }
                catch (SocketException) { return; }
                catch (ObjectDisposedException) { return; }
                catch (InvalidOperationException) { return; }
                var t = new Thread(delegate() { try { Serve(c); } catch (Exception) { } finally { c.Close(); } }, 256 * 1024);
                t.IsBackground = true;
                t.Start();
            }
        }

        void Serve(TcpClient c)
        {
            c.NoDelay = true;
            c.ReceiveTimeout = 60000;
            c.SendTimeout = 60000;
            using (var game = new SslStream(c.GetStream(), false))
            {
                game.AuthenticateAsServer(paper, false, SslProtocols.Tls12, false);
                var got = new MemoryStream();
                while (One(game, got)) { }
            }
        }

        /// <summary>One question of the game. False: the line can be closed.</summary>
        bool One(Stream game, MemoryStream got)
        {
            var block = new byte[16384];
            int end;
            while ((end = HeadEnd(got)) < 0)
            {
                if (got.Length > 65536) return false;
                int n = game.Read(block, 0, block.Length);
                if (n <= 0) return false;
                got.Write(block, 0, n);
            }
            byte[] all = got.ToArray();
            string head = Encoding.GetEncoding(28591).GetString(all, 0, end);
            Match m = Asset.Match(head);
            if (m.Success)
            {
                byte[] file = files.Read(m.Groups[1].Value);
                if (file != null)
                {
                    Interlocked.Increment(ref FromHere);
                    bool last = Closing.IsMatch(head);
                    byte[] top = Encoding.ASCII.GetBytes((file.Length > 0 ? "HTTP/1.1 200 OK" : "HTTP/1.1 404 Not Found") + "\r\nServer: StealthyGames\r\nDate: " + DateTime.UtcNow.ToString("r") + "\r\nContent-Length: " + file.Length + (last ? "\r\nConnection: close" : "") + "\r\n\r\n");
                    var answer = new byte[top.Length + file.Length];
                    Buffer.BlockCopy(top, 0, answer, 0, top.Length);
                    Buffer.BlockCopy(file, 0, answer, top.Length, file.Length);
                    game.Write(answer, 0, answer.Length);
                    game.Flush();
                    got.SetLength(0);
                    got.Write(all, end, all.Length - end);
                    return !last;
                }
            }
            Interlocked.Increment(ref PassedOn);
            int began = Environment.TickCount;
            PassOn(game, head, all, end, block);
            if (Passed != null) Passed(head.Substring(0, head.IndexOf('\r')), Environment.TickCount - began);
            return false;
        }

        static int HeadEnd(MemoryStream s)
        {
            byte[] b = s.GetBuffer();
            for (int i = 3; i < s.Length; i++) if (b[i] == 10 && b[i - 1] == 13 && b[i - 2] == 10 && b[i - 3] == 13) return i + 1;
            return -1;
        }

        void PassOn(Stream game, string head, byte[] all, int end, byte[] block)
        {
            Match m = Length.Match(head);
            long left = m.Success ? long.Parse(m.Groups[1].Value) : 0;
            if (head.IndexOf("\r\nExpect:", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                byte[] go = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                game.Write(go, 0, go.Length);
                game.Flush();
            }
            var top = new StringBuilder();
            foreach (string line in head.Substring(0, head.Length - 4).Split(new[] { "\r\n" }, StringSplitOptions.None))
                if (!line.StartsWith("Connection:", StringComparison.OrdinalIgnoreCase) && !line.StartsWith("Expect:", StringComparison.OrdinalIgnoreCase)) top.Append(line).Append("\r\n");
            top.Append("Connection: close\r\n\r\n");
            using (var far = new TcpClient())
            {
                far.NoDelay = true;
                far.Connect(host, port);
                far.ReceiveTimeout = 60000;
                far.SendTimeout = 60000;
                // The game server makes its own certificate, and the game never checked it either.
                using (var server = new SslStream(far.GetStream(), false, delegate { return true; }))
                {
                    server.AuthenticateAsClient(host, null, SslProtocols.Tls12, false);
                    byte[] h = Encoding.GetEncoding(28591).GetBytes(top.ToString());
                    server.Write(h, 0, h.Length);
                    int have = (int)Math.Min(left, all.Length - end);
                    if (have > 0) server.Write(all, end, have);         // never an empty write: the server would leave it unread and cut its answer short
                    left -= have;
                    while (left > 0)
                    {
                        int n = game.Read(block, 0, (int)Math.Min(left, block.Length));
                        if (n <= 0) return;
                        server.Write(block, 0, n);
                        left -= n;
                    }
                    server.Flush();
                    int k;
                    while ((k = Next(server, block)) > 0) game.Write(block, 0, k);
                    game.Flush();
                }
            }
        }

        static int Next(Stream s, byte[] block)
        {
            try { return s.Read(block, 0, block.Length); }
            catch (IOException) { return 0; }                                  // the server just hangs up after its answer
        }
    }
}
