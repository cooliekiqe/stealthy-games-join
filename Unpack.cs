// Stealthy Games - unpacks the game archive (.7z).
// Windows 11 can open this kind of archive, Windows 10 cannot, so the program does it by itself.
// It knows only what that one archive needs: LZMA, LZMA2, the delta filter and the x86 filter.
// Every file is compared with the checksum in the archive.

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;

namespace StealthyGames
{
    /// <summary>One LZMA stream, or a row of LZMA2 chunks. What comes out stays in Window, because later bytes are copied from earlier ones.</summary>
    sealed class Lzma
    {
        // where each group of chances starts in the table p
        const int Match = 0, Rep = 192, RepG0 = 204, RepG1 = 216, RepG2 = 228, Rep0Long = 240, Slot = 432,
                  Special = 688, Align = 803, Length = 819, RepLength = 1333, Literal = 1847;

        public readonly byte[] Window;
        public int At;                                          // the next free place in Window
        readonly int reach;                                     // how far back a copy may go
        int start;                                              // the first byte that may be copied
        uint total;                                             // bytes since the last fresh start
        readonly ushort[] p = new ushort[Literal + (0x300 << 4)];
        int lc, lpMask, pbMask, state;
        uint rep0, rep1, rep2, rep3, range, code;
        byte[] from;
        int next;

        public Lzma(int reach, int room)
        {
            this.reach = reach;
            Window = new byte[room];
        }

        public void Settings(int d)
        {
            int lp = d / 9 % 5;
            lc = d % 9;
            lpMask = (1 << lp) - 1;
            pbMask = (1 << d / 45) - 1;
            if (d >= 225 || lc + lp > 4) throw new InvalidDataException();
        }

        public void FreshState()
        {
            for (int i = 0; i < p.Length; i++) p[i] = 1024;
            state = 0;
            rep0 = rep1 = rep2 = rep3 = 0;
        }

        public void FreshStart()
        {
            start = At;
            total = 0;
        }

        /// <summary>Makes sure the next piece fits. What is too far back to be copied again is thrown away.</summary>
        public void MakeRoom(int size)
        {
            if (At + size <= Window.Length) return;
            int n = Math.Min(At - start, reach);
            Buffer.BlockCopy(Window, At - n, Window, 0, n);
            At = n;
            start = 0;
        }

        /// <summary>A piece that was not packed.</summary>
        public void Store(byte[] data, int size)
        {
            Buffer.BlockCopy(data, 0, Window, At, size);
            At += size;
            total += (uint)size;
        }

        /// <summary>Unpacks exactly size bytes into Window.</summary>
        public void Run(byte[] data, int packed, int size)
        {
            from = data;
            next = 5;
            range = 0xFFFFFFFF;
            code = (uint)(data[1] << 24 | data[2] << 16 | data[3] << 8 | data[4]);
            byte[] w = Window;
            int at = At, end = At + size;
            while (at < end)
            {
                int ps = (int)total & pbMask;
                if (Bit(Match + (state << 4) + ps) == 0)
                {
                    int before = at > start ? w[at - 1] : 0;
                    int lit = Literal + 0x300 * ((((int)total & lpMask) << lc) + (before >> 8 - lc)), symbol = 1;
                    if (state >= 7)
                    {
                        int old = w[Back(at, rep0)];
                        while (symbol < 0x100)
                        {
                            int o = old >> 7 & 1, b = Bit(lit + (1 + o << 8) + symbol);
                            old <<= 1;
                            symbol = symbol << 1 | b;
                            if (o != b) break;
                        }
                    }
                    while (symbol < 0x100) symbol = symbol << 1 | Bit(lit + symbol);
                    w[at++] = (byte)symbol;
                    total++;
                    state = state < 4 ? 0 : state < 10 ? state - 3 : state - 6;
                    continue;
                }
                int length;
                if (Bit(Rep + state) == 0)                      // a copy from a new distance
                {
                    rep3 = rep2;
                    rep2 = rep1;
                    rep1 = rep0;
                    length = ReadLength(Length, ps);
                    state = state < 7 ? 7 : 10;
                    rep0 = Distance(Math.Min(length, 3));
                }
                else                                            // one of the last four distances again
                {
                    if (Bit(RepG0 + state) != 0)
                    {
                        uint d = rep1;
                        if (Bit(RepG1 + state) != 0)
                        {
                            d = rep2;
                            if (Bit(RepG2 + state) != 0)
                            {
                                d = rep3;
                                rep3 = rep2;
                            }
                            rep2 = rep1;
                        }
                        rep1 = rep0;
                        rep0 = d;
                    }
                    else if (Bit(Rep0Long + (state << 4) + ps) == 0)
                    {
                        w[at] = w[Back(at, rep0)];
                        at++;
                        total++;
                        state = state < 7 ? 9 : 11;
                        continue;
                    }
                    length = ReadLength(RepLength, ps);
                    state = state < 7 ? 8 : 11;
                }
                length += 2;
                if (length > end - at) throw new InvalidDataException();
                total += (uint)length;
                for (int back = Back(at, rep0); length > 0; length--) w[at++] = w[back++];
            }
            At = at;
            if (next != packed || code != 0) throw new InvalidDataException();
        }

        int Back(int at, uint distance)
        {
            if (distance >= (uint)(at - start) || distance >= (uint)reach) throw new InvalidDataException();
            return at - (int)distance - 1;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        int Bit(int i)
        {
            uint chance = p[i], bound = (range >> 11) * chance;
            int b = 0;
            if (code < bound)
            {
                range = bound;
                p[i] = (ushort)(chance + (2048 - chance >> 5));
            }
            else
            {
                range -= bound;
                code -= bound;
                p[i] = (ushort)(chance - (chance >> 5));
                b = 1;
            }
            if (range < 1 << 24)
            {
                range <<= 8;
                code = code << 8 | from[next++];
            }
            return b;
        }

        int Tree(int first, int bits)
        {
            int m = 1;
            for (int i = 0; i < bits; i++) m = m << 1 | Bit(first + m);
            return m - (1 << bits);
        }

        uint TreeBackwards(int first, int bits)
        {
            int m = 1;
            uint v = 0;
            for (int i = 0; i < bits; i++)
            {
                int b = Bit(first + m);
                m = m << 1 | b;
                v |= (uint)b << i;
            }
            return v;
        }

        int ReadLength(int first, int ps)
        {
            if (Bit(first) == 0) return Tree(first + 2 + (ps << 3), 3);
            if (Bit(first + 1) == 0) return 8 + Tree(first + 130 + (ps << 3), 3);
            return 16 + Tree(first + 258, 8);
        }

        uint Distance(int length)
        {
            int slot = Tree(Slot + (length << 6), 6);
            if (slot < 4) return (uint)slot;
            int bits = (slot >> 1) - 1;
            uint d = (uint)(2 | slot & 1) << bits, v = 0;
            if (slot < 14) return d + TreeBackwards(Special + (int)d - slot, bits);
            for (int i = bits - 4; i > 0; i--)
            {
                range >>= 1;
                uint b = code >= range ? 1u : 0u;
                if (b != 0) code -= range;
                v = v << 1 | b;
                if (range < 1 << 24)
                {
                    range <<= 8;
                    code = code << 8 | from[next++];
                }
            }
            return d + (v << 4) + TreeBackwards(Align, 4);
        }
    }

    /// <summary>Reads a .7z file and writes everything in it to a folder.</summary>
    sealed class SevenZip
    {
        class Step                                              // the method, then the filters
        {
            public long Id;
            public byte[] Settings;
        }

        class Block                                             // files that were packed together
        {
            public readonly List<Step> Steps = new List<Step>();
            public long Start, Packed, Size;
            public int Files = 1;
            public uint? Sum;
        }

        class Entry
        {
            public string Name;
            public long Size;
            public uint? Sum;
            public bool Folder, Empty;
        }

        delegate void Taker(byte[] data, int at, int size);

        readonly Stream file;
        readonly Func<double, bool> tell;
        readonly List<Block> blocks = new List<Block>();
        readonly List<Entry> entries = new List<Entry>(), full = new List<Entry>();     // everything, and only what has something in it
        long all, done;

        SevenZip(Stream file, Func<double, bool> tell)
        {
            this.file = file;
            this.tell = tell;
        }

        /// <param name="tell">Gets how far it is (0 to 1), and gives back false to stop.</param>
        public static void Unpack(string archive, string folder, Func<double, bool> tell)
        {
            using (var f = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 17))
            {
                try
                {
                    var z = new SevenZip(f, tell);
                    z.ReadContents();
                    z.Write(Path.GetFullPath(folder).TrimEnd('\\') + "\\");
                }
                catch (IndexOutOfRangeException) { throw new InvalidDataException(); }
            }
        }

        // ---- the list of what is in the archive

        void ReadContents()
        {
            byte[] head = Take(32);
            if (head[0] != '7' || head[1] != 'z' || head[2] != 0xBC || head[3] != 0xAF) throw new InvalidDataException();
            file.Position = 32 + BitConverter.ToInt64(head, 12);
            byte[] list = Take(checked((int)BitConverter.ToInt64(head, 20)));
            if (Crc.Of(0, list, 0, list.Length) != BitConverter.ToUInt32(head, 28)) throw new InvalidDataException();
            var r = new Reader(list);
            int kind = r.Byte();
            if (kind == 23)                                     // the list itself is packed too
            {
                ReadBlocks(r);
                list = Whole(blocks[0]);
                if (Crc.Of(0, list, 0, list.Length) != blocks[0].Sum) throw new InvalidDataException();
                blocks.Clear();
                full.Clear();
                r = new Reader(list);
                kind = r.Byte();
            }
            if (kind != 1 || r.Byte() != 4) throw new InvalidDataException();
            ReadBlocks(r);
            if (r.Byte() != 5) throw new InvalidDataException();
            ReadNames(r);
        }

        void ReadBlocks(Reader r)
        {
            // where the packed data is
            if (r.Byte() != 6) throw new InvalidDataException();
            long at = 32 + r.Number();
            var packed = new long[r.Count()];
            int kind;
            while ((kind = r.Byte()) != 0)
            {
                if (kind == 9) for (int i = 0; i < packed.Length; i++) packed[i] = r.Number();
                else if (kind == 10) r.Sums(packed.Length);
                else throw new InvalidDataException();
            }

            // how it was packed
            if (r.Byte() != 7 || r.Byte() != 11 || r.Count() != packed.Length || r.Byte() != 0) throw new InvalidDataException();
            foreach (long size in packed)
            {
                var b = new Block { Start = at, Packed = size };
                at += size;
                int steps = r.Count();
                for (int i = 0; i < steps; i++)
                {
                    int flags = r.Byte();
                    if ((flags & 0xD0) != 0) throw new InvalidDataException();      // more than one way in: not in our archive
                    var s = new Step();
                    foreach (byte x in r.Bytes(flags & 15)) s.Id = s.Id << 8 | x;
                    s.Settings = r.Bytes((flags & 32) != 0 ? r.Count() : 0);
                    b.Steps.Add(s);
                }
                for (int i = 1; i < steps; i++)                 // every step takes what the one before gives
                    if (r.Number() != i || r.Number() != i - 1) throw new InvalidDataException();
                blocks.Add(b);
            }
            if (r.Byte() != 12) throw new InvalidDataException();
            foreach (Block b in blocks)
                foreach (Step s in b.Steps) b.Size = r.Number();
            kind = r.Byte();
            if (kind == 10)
            {
                uint?[] sums = r.Sums(blocks.Count);
                for (int i = 0; i < sums.Length; i++) blocks[i].Sum = sums[i];
                kind = r.Byte();
            }
            if (kind != 0) throw new InvalidDataException();

            // how the blocks are cut into files
            bool cut = r.Byte() == 8;
            if (cut) kind = r.Byte();
            if (kind == 13)
            {
                foreach (Block b in blocks) b.Files = r.Count();
                kind = r.Byte();
            }
            foreach (Block b in blocks)
            {
                long left = b.Size;
                for (int i = 1; i <= b.Files; i++)
                {
                    long n = i == b.Files ? left : r.Number();
                    left -= n;
                    if (n <= 0 || left < 0) throw new InvalidDataException();
                    full.Add(new Entry { Size = n, Sum = b.Files == 1 ? b.Sum : null });
                }
            }
            if (!cut) return;
            if (kind == 9) kind = r.Byte();
            if (kind == 10)
            {
                List<Entry> open = full.FindAll(delegate(Entry x) { return x.Sum == null; });
                uint?[] sums = r.Sums(open.Count);
                for (int i = 0; i < sums.Length; i++) open[i].Sum = sums[i];
                kind = r.Byte();
            }
            if (kind != 0 || r.Byte() != 0) throw new InvalidDataException();
        }

        void ReadNames(Reader r)
        {
            int count = r.Count(), kind;
            var names = new string[count];
            var empty = new bool[count];
            bool[] file = null;                                 // which of the empty things are files, not folders
            while ((kind = r.Byte()) != 0)
            {
                int size = r.Count(), end = r.At + size;
                if (kind == 14) empty = r.Bits(count);
                if (kind == 15) file = r.Bits(Array.FindAll(empty, delegate(bool x) { return x; }).Length);
                if (kind == 17 && r.Byte() == 0)
                    for (int i = 0; i < count; i++) names[i] = r.Text();
                r.At = end;                                     // dates and the like are not needed
            }
            int e = 0, f = 0;
            for (int i = 0; i < count; i++)
            {
                Entry x = empty[i] ? new Entry { Empty = true, Folder = file == null || !file[e] } : full[f++];
                if (empty[i]) e++;
                x.Name = names[i];
                entries.Add(x);
            }
            if (f != full.Count) throw new InvalidDataException();
        }

        // ---- unpacking

        void Write(string root)
        {
            var made = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Entry x in entries)
            {
                string path = Place(root, x.Name), parent = x.Folder ? path : Path.GetDirectoryName(path);
                if (made.Add(parent)) Directory.CreateDirectory(parent);
                if (x.Empty && !x.Folder) File.WriteAllBytes(path, new byte[0]);
            }
            foreach (Block b in blocks) all += b.Size;
            done = 0;
            int first = 0;
            foreach (Block b in blocks)
            {
                using (var to = new Cutter(root, full.GetRange(first, b.Files)))
                {
                    if (b.Steps.Count == 1) Pour(b, to.Add);
                    else
                    {
                        byte[] data = Whole(b);
                        to.Add(data, 0, data.Length);
                    }
                }
                first += b.Files;
            }
        }

        static string Place(string root, string name)
        {
            string path = Path.GetFullPath(Path.Combine(root, name.Replace('/', '\\')));
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();       // never outside our own folder
            return path;
        }

        /// <summary>A whole block at once, with its filters.</summary>
        byte[] Whole(Block b)
        {
            var data = new byte[checked((int)b.Size)];
            int n = 0;
            Pour(b, delegate(byte[] from, int at, int size) { Buffer.BlockCopy(from, at, data, n, size); n += size; });
            for (int i = 1; i < b.Steps.Count; i++)
            {
                if (b.Steps[i].Id == 0x03) Delta(data, b.Steps[i].Settings[0] + 1);
                else if (b.Steps[i].Id == 0x03030103) X86(data);
                else throw new InvalidDataException();
            }
            return data;
        }

        void Pour(Block b, Taker to)
        {
            file.Position = b.Start;
            Step how = b.Steps[0];
            if (how.Id == 0x030101)                             // LZMA: only the list of files
            {
                int size = checked((int)b.Size), packed = checked((int)b.Packed);
                var one = new Lzma(size, size);
                one.Settings(how.Settings[0]);
                one.FreshState();
                one.Run(Take(packed), packed, size);
                to(one.Window, 0, size);
                return;
            }
            if (how.Id != 0x21 || how.Settings[0] > 30) throw new InvalidDataException();
            int reach = (int)Math.Min(Math.Max(b.Size, 4096), (2 | how.Settings[0] & 1) << how.Settings[0] / 2 + 11);
            var z = new Lzma(reach, 2 * reach + (1 << 21));
            long left = b.Size;
            for (int kind = file.ReadByte(); kind != 0; kind = file.ReadByte())
            {
                if (kind < 0 || kind > 2 && kind < 0x80) throw new InvalidDataException();
                bool stored = kind < 0x80;
                int size = (stored ? 0 : (kind & 31) << 16) + (file.ReadByte() << 8 | file.ReadByte()) + 1;
                if (size <= 0 || size > left) throw new InvalidDataException();
                z.MakeRoom(size);
                if (kind == 1 || kind >= 0xE0) z.FreshStart();
                if (stored) z.Store(Take(size), size);
                else
                {
                    int packed = (file.ReadByte() << 8 | file.ReadByte()) + 1;
                    if (kind >= 0xC0) z.Settings(file.ReadByte());
                    if (kind >= 0xA0) z.FreshState();
                    z.Run(Take(packed), packed, size);
                }
                to(z.Window, z.At - size, size);
                left -= size;
                done += size;
                if (all > 0 && !tell((double)done / all)) throw new OperationCanceledException();
            }
            if (left != 0) throw new InvalidDataException();
        }

        static void Delta(byte[] d, int far)
        {
            for (int i = far; i < d.Length; i++) d[i] += d[i - far];
        }

        /// <summary>Programs pack better when their jumps are stored as places instead of distances. This turns them back.</summary>
        static void X86(byte[] d)
        {
            int last = -1;
            uint mask = 0;
            for (int at = 0; at < d.Length - 4; at++)
            {
                if ((d[at] & 0xFE) != 0xE8) continue;
                mask = at - last > 3 ? 0 : mask << at - last - 1 & 7;
                last = at;
                int skip = mask == 0 ? 0 : mask == 1 ? 1 : mask < 4 ? 2 : 3;
                bool other = mask == 3 || mask > 4 || mask != 0 && Edge(d[at + 4 - skip]);
                if (other || !Edge(d[at + 4]))                  // looks like a jump, but is not one
                {
                    mask = mask << 1 & 7 | 1;
                    continue;
                }
                uint v = BitConverter.ToUInt32(d, at + 1) - (uint)(at + 5);
                while (mask != 0 && Edge((byte)(v >> 24 - 8 * skip))) v = (v ^ (1u << 32 - 8 * skip) - 1) - (uint)(at + 5);
                d[at + 1] = (byte)v;
                d[at + 2] = (byte)(v >> 8);
                d[at + 3] = (byte)(v >> 16);
                d[at + 4] = (byte)((v >> 24 & 1) == 0 ? 0 : 255);
                at += 4;
            }
        }

        static bool Edge(byte b) { return b == 0 || b == 255; }

        byte[] Take(int size)
        {
            var d = new byte[size];
            for (int n = 0; n < size;)
            {
                int got = file.Read(d, n, size - n);
                if (got <= 0) throw new InvalidDataException();
                n += got;
            }
            return d;
        }

        /// <summary>Cuts a block into its files and checks each one.</summary>
        sealed class Cutter : IDisposable
        {
            readonly string root;
            readonly List<Entry> list;
            int now;
            long left;
            uint sum;
            FileStream to;

            public Cutter(string root, List<Entry> list)
            {
                this.root = root;
                this.list = list;
            }

            public void Add(byte[] data, int at, int size)
            {
                while (size > 0)
                {
                    if (to == null)
                    {
                        to = File.Create(Place(root, list[now].Name));
                        left = list[now].Size;
                        sum = 0;
                    }
                    int n = (int)Math.Min(size, left);
                    to.Write(data, at, n);
                    sum = Crc.Of(sum, data, at, n);
                    at += n;
                    size -= n;
                    left -= n;
                    if (left > 0) return;
                    to.Dispose();
                    to = null;
                    if (sum != list[now].Sum) throw new InvalidDataException();
                    now++;
                }
            }

            public void Dispose()
            {
                if (to != null) to.Dispose();
            }
        }

        /// <summary>The small language the list of files is written in.</summary>
        sealed class Reader
        {
            readonly byte[] d;
            public int At;

            public Reader(byte[] data) { d = data; }

            public int Byte() { return d[At++]; }

            public byte[] Bytes(int n)
            {
                var x = new byte[n];
                for (int i = 0; i < n; i++) x[i] = d[At++];
                return x;
            }

            public long Number()                                // the first byte also tells how many bytes follow
            {
                int first = Byte();
                long v = 0;
                for (int i = 0; i < 8; i++)
                {
                    int bit = 0x80 >> i;
                    if ((first & bit) == 0) return v | (long)(first & bit - 1) << 8 * i;
                    v |= (long)Byte() << 8 * i;
                }
                return v;
            }

            public int Count()
            {
                long v = Number();
                if (v < 0 || v > d.Length) throw new InvalidDataException();
                return (int)v;
            }

            public bool[] Bits(int n)
            {
                var x = new bool[n];
                int b = 0;
                for (int i = 0; i < n; i++)
                {
                    if (i % 8 == 0) b = Byte();
                    x[i] = (b >> 7 - i % 8 & 1) != 0;
                }
                return x;
            }

            public uint?[] Sums(int n)
            {
                bool[] has = Byte() == 0 ? Bits(n) : null;
                var x = new uint?[n];
                for (int i = 0; i < n; i++)
                    if (has == null || has[i]) x[i] = BitConverter.ToUInt32(Bytes(4), 0);
                return x;
            }

            public string Text()
            {
                var s = new StringBuilder();
                while (true)
                {
                    int low = Byte(), c = low | Byte() << 8;
                    if (c == 0) return s.ToString();
                    s.Append((char)c);
                }
            }
        }
    }

    /// <summary>The usual checksum (CRC-32).</summary>
    static class Crc
    {
        static readonly uint[] Table = MakeTable();

        static uint[] MakeTable()
        {
            var t = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint x = i;
                for (int k = 0; k < 8; k++) x = (x & 1) != 0 ? x >> 1 ^ 0xEDB88320 : x >> 1;
                t[i] = x;
            }
            return t;
        }

        public static uint Of(uint sum, byte[] d, int at, int size)
        {
            sum = ~sum;
            for (int end = at + size; at < end; at++) sum = Table[(byte)sum ^ d[at]] ^ sum >> 8;
            return ~sum;
        }
    }
}
