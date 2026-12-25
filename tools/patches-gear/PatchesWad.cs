// Adds Patches.wad's files to a Root.wad, or takes them out again (install.ps1). Windows PowerShell compiles it, so it
// keeps to C# 5. A KIWAD archive is a table of its files, then their bytes: new bytes go at the end of the archive, and
// the first few files move there too, to make room for the longer table.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

public static class PatchesWad {

    private const string MANIFEST = "TemplateManifest.xml";
    // What tells this script's files, template numbers' files and texts from the game's.
    private static readonly string[] s_files = { "ObjectData/Patches_Recipes/", "ObjectData/Reagents/Patches-" };
    private static readonly string[] s_textKeys = { "PatchlingName", "PatchlingDesc", "GearSet_Patches_" };
    private static readonly Encoding s_latin = Encoding.GetEncoding(28591);

    private sealed class Entry { public string Name; public uint Offset, Size, Packed, Checksum; public byte IsPacked; }

    private sealed class Archive : IDisposable {
        public readonly FileStream Stream;
        public readonly uint Version;
        public readonly List<Entry> Entries = new List<Entry>();
        private readonly byte[] _extra;

        public Archive(string path, bool write) {
            Stream = new FileStream(path, FileMode.Open, write ? FileAccess.ReadWrite : FileAccess.Read, FileShare.Read, 1 << 16);
            var reader = new BinaryReader(Stream, s_latin);
            if (s_latin.GetString(reader.ReadBytes(5)) != "KIWAD") throw new InvalidDataException(path + " is not a game archive.");
            Version = reader.ReadUInt32();
            var count = reader.ReadUInt32();
            _extra = reader.ReadBytes(Version >= 2 ? 1 : 0);
            for (var i = 0; i < count; i++) {
                var entry = new Entry { Offset = reader.ReadUInt32(), Size = reader.ReadUInt32(), Packed = reader.ReadUInt32(),
                    IsPacked = reader.ReadByte(), Checksum = reader.ReadUInt32() };
                entry.Name = s_latin.GetString(reader.ReadBytes(reader.ReadInt32())).TrimEnd('\0');
                Entries.Add(entry);
            }
        }

        private static uint Stored(Entry entry) { return entry.IsPacked != 0 ? entry.Packed : entry.Size; }

        private byte[] Raw(Entry entry) {
            var data = new byte[Stored(entry)];
            Stream.Position = entry.Offset;
            for (var at = 0; at < data.Length;) {
                var read = Stream.Read(data, at, data.Length - at);
                if (read <= 0) throw new EndOfStreamException(entry.Name);
                at += read;
            }
            return data;
        }

        public byte[] Read(string name) {
            var entry = Entries.Single(e => e.Name == name);
            return entry.IsPacked != 0 ? Unzip(Raw(entry), 0) : Raw(entry);
        }

        public void Put(string name, byte[] data) {
            var entry = Entries.FirstOrDefault(e => e.Name == name);
            if (entry == null) Entries.Add(entry = new Entry { Name = name });
            entry.Size = (uint) data.Length;
            entry.Packed = uint.MaxValue;
            entry.IsPacked = 0;
            entry.Checksum = Checksum(data);
            Append(entry, data);
        }

        private void Append(Entry entry, byte[] data) {
            Stream.Position = Stream.Length;
            if (Stream.Length + data.Length > uint.MaxValue) throw new InvalidDataException("The archive would be too large.");
            entry.Offset = (uint) Stream.Length;
            Stream.Write(data, 0, data.Length);
        }

        public void WriteTable() {
            var end = 13 + _extra.Length + Entries.Sum(e => 21L + s_latin.GetByteCount(e.Name) + 1);
            foreach (var entry in Entries.Where(e => e.Offset < end && Stored(e) > 0).ToList()) Append(entry, Raw(entry));
            Entries.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
            var table = new MemoryStream();
            var writer = new BinaryWriter(table);
            writer.Write(s_latin.GetBytes("KIWAD")); writer.Write(Version); writer.Write((uint) Entries.Count); writer.Write(_extra);
            foreach (var entry in Entries) {
                var name = s_latin.GetBytes(entry.Name + "\0");
                writer.Write(entry.Offset); writer.Write(entry.Size); writer.Write(entry.Packed); writer.Write(entry.IsPacked);
                writer.Write(entry.Checksum); writer.Write(name.Length); writer.Write(name);
            }
            Stream.Position = 0;
            table.WriteTo(Stream);
        }

        public void Dispose() { Stream.Dispose(); }
    }

    public static void Install(string wad, string pack) {
        Remove(wad);
        using (var source = new Archive(pack, false))
        using (var target = new Archive(wad, true)) {
            foreach (var entry in source.Entries.Where(e => !e.Name.EndsWith(".txt"))) target.Put(entry.Name, source.Read(entry.Name));
            var ids = Lines(source, "ids.txt").ToDictionary(l => uint.Parse(l[0]), l => l[1]);
            var texts = Lines(source, "texts.txt");
            Change(target, ids, texts);
            target.WriteTable();
        }
    }

    public static void Remove(string wad) {
        using (var target = new Archive(wad, true)) {
            if (target.Entries.RemoveAll(e => IsOurs(e.Name)) == 0) return;
            Change(target, new Dictionary<uint, string>(), new List<string[]>());
            target.WriteTable();
        }
    }

    private static bool IsOurs(string file) { return s_files.Any(f => file.StartsWith(f, StringComparison.Ordinal)); }

    private static List<string[]> Lines(Archive pack, string file) {
        return s_latin.GetString(pack.Read(file)).Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split('\t')).ToList();
    }

    private static void Change(Archive wad, Dictionary<uint, string> ids, List<string[]> texts) {
        wad.Put(MANIFEST, WithTemplates(wad.Read(MANIFEST), ids));
        // Every language gets the English texts, as the game shows a key it has no text for as nothing.
        foreach (var table in new[] { "Reagents", "Crafting" })
            foreach (var file in wad.Entries.Select(e => e.Name).Where(n => n.StartsWith("Locale/") && n.EndsWith("/" + table + ".lang")).ToList())
                wad.Put(file, WithTexts(wad.Read(file), texts.Where(t => t[0] == table)));
    }

    // A text file: a title line, then for each text its key, a note (empty) and its words.
    private static byte[] WithTexts(byte[] file, IEnumerable<string[]> added) {
        var text = Encoding.Unicode.GetString(file);
        var lines = text.Split(new[] { "\r\n" }, StringSplitOptions.None).ToList();
        if (lines[lines.Count - 1].Length == 0) lines.RemoveAt(lines.Count - 1);
        if (lines.Count % 3 != 1) throw new InvalidDataException("A text file is not in the form expected.");
        for (var i = lines.Count - 3; i > 0; i -= 3)
            if (s_textKeys.Any(k => lines[i].StartsWith(k, StringComparison.Ordinal))) lines.RemoveRange(i, 3);
        foreach (var line in added) { lines.Add(line[1]); lines.Add(""); lines.Add(line[2]); }
        return Encoding.Unicode.GetBytes(string.Join("\r\n", lines) + "\r\n");
    }

    // The template list: 13 bytes, then a zlib-packed object: class, size, property size, property, count, entries. An
    // entry: class, size, then the file's name and number as properties. Sizes are in bits; entries go by number.
    private static byte[] WithTemplates(byte[] file, Dictionary<uint, string> added) {
        var body = Unzip(file, 13);
        if (BitConverter.ToUInt32(file, 0) != 0x644E4942 || file[4] != 0x0F || (body[16] & 1) != 1) throw new InvalidDataException("The template list is not in the form expected.");
        var list = new List<KeyValuePair<uint, byte[]>>();
        for (var at = 20; at < body.Length;) {
            var length = 4 + (int) (BitConverter.ToUInt32(body, at + 4) / 8);
            var entry = new byte[length];
            Buffer.BlockCopy(body, at, entry, 0, length);
            at += length;
            var name = (entry[16] & 1) == 1 ? 20 : 17;
            if (!IsOurs(s_latin.GetString(entry, name, length - 12 - name))) list.Add(new KeyValuePair<uint, byte[]>(BitConverter.ToUInt32(entry, length - 4), entry));
        }
        if (list.Count == 0) throw new InvalidDataException("The template list is empty.");
        foreach (var add in added) {
            if (list.Any(e => e.Key == add.Key)) throw new InvalidDataException("The game now uses the template number " + add.Key + ".");
            list.Add(new KeyValuePair<uint, byte[]>(add.Key, TemplateEntry(body, add.Key, add.Value)));
        }
        var result = new MemoryStream();
        var writer = new BinaryWriter(result);
        writer.Write(new byte[20]);
        foreach (var entry in list.OrderBy(e => e.Key)) writer.Write(entry.Value);
        var bytes = result.ToArray();
        Buffer.BlockCopy(body, 0, bytes, 0, 20);
        Buffer.BlockCopy(BitConverter.GetBytes((uint) (bytes.Length - 4) * 8), 0, bytes, 4, 4);
        Buffer.BlockCopy(BitConverter.GetBytes((uint) (bytes.Length - 8) * 8), 0, bytes, 8, 4);
        Buffer.BlockCopy(BitConverter.GetBytes((uint) list.Count * 2 + 1), 0, bytes, 16, 4);
        return file.Take(9).Concat(BitConverter.GetBytes(bytes.Length)).Concat(Zip(bytes)).ToArray();
    }

    // Made like the list's first entry (its class and property hashes).
    private static byte[] TemplateEntry(byte[] body, uint id, string name) {
        var text = s_latin.GetBytes(name);
        var stored = (text.Length < 128 ? new[] { (byte) (text.Length * 2) } : BitConverter.GetBytes(text.Length * 2 + 1)).Concat(text).ToArray();
        var first = 4 + (int) (BitConverter.ToUInt32(body, 24) / 8);
        return body.Skip(20).Take(4).Concat(BitConverter.GetBytes((4 + 8 + stored.Length + 12) * 8))
            .Concat(BitConverter.GetBytes((8 + stored.Length) * 8)).Concat(body.Skip(32).Take(4)).Concat(stored)
            .Concat(body.Skip(20 + first - 12).Take(8)).Concat(BitConverter.GetBytes(id)).ToArray();
    }

    private static byte[] Unzip(byte[] data, int start) {
        using (var source = new DeflateStream(new MemoryStream(data, start + 2, data.Length - start - 2), CompressionMode.Decompress)) {
            var result = new MemoryStream();
            source.CopyTo(result);
            return result.ToArray();
        }
    }

    private static byte[] Zip(byte[] data) {
        var result = new MemoryStream();
        result.WriteByte(0x78); result.WriteByte(0x9C);
        using (var target = new DeflateStream(result, CompressionLevel.Optimal, true)) target.Write(data, 0, data.Length);
        uint a = 1, b = 0;
        foreach (var x in data) { a = (a + x) % 65521; b = (b + a) % 65521; }
        foreach (var part in new[] { b >> 8, b, a >> 8, a }) result.WriteByte((byte) part);
        return result.ToArray();
    }

    private static uint[] s_table;

    // The archives' checksum, of the bytes as stored: CRC-32 that starts at 0 and is not inverted.
    private static uint Checksum(byte[] data) {
        if (s_table == null) s_table = Enumerable.Range(0, 256).Select(n => {
            var value = (uint) n;
            for (var i = 0; i < 8; i++) value = (value & 1) != 0 ? value >> 1 ^ 0xEDB88320 : value >> 1;
            return value;
        }).ToArray();
        uint crc = 0;
        foreach (var x in data) crc = s_table[(crc ^ x) & 0xFF] ^ crc >> 8;
        return crc;
    }

}
