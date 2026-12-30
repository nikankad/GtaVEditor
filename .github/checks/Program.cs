using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using SaveEditor.GtaV;

// Synthetic inputs only: these checks never need a game installation, player save, or production key.
var work = Directory.CreateTempSubdirectory("gtav-checks-").FullName;
int passed = 0, failed = 0;
try
{
    Check("Unedited encrypted saves round-trip byte-for-byte", () =>
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var bytes = Save(key);
        var path = Path.Combine(work, "roundtrip");
        File.WriteAllBytes(path, bytes);
        var doc = GtaVSaveDocument.Load(path, key);
        Assert(doc.Integrity.IsValid && !doc.HasChanges);
        Assert(bytes.SequenceEqual(doc.ToBytes()));
    });
    Check("Saving rebases changes and reopens with a valid checksum", () =>
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var path = Path.Combine(work, "edited");
        File.WriteAllBytes(path, Save(key));
        var doc = GtaVSaveDocument.Load(path, key);
        doc.Title = "Edited";
        Assert(doc.HasChanges);
        doc.Save(path);
        Assert(!doc.HasChanges && doc.FilePath == path);
        var result = GtaVSaveDocument.Load(path, key);
        Assert(result.Title == "Edited" && result.Integrity.IsValid);
    });
    Check("Saving preserves a pre-existing .tmp file", () =>
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var path = Path.Combine(work, "temp-collision");
        File.WriteAllBytes(path, Save(key));
        File.WriteAllText(path + ".tmp", "Keep me");
        var doc = GtaVSaveDocument.Load(path, key);
        doc.Title = "Another title";
        doc.Save(path);
        Assert(File.ReadAllText(path + ".tmp") == "Keep me");
    });
    Check("Failed writes clean up owned temporary files and retain changes", () =>
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var path = Path.Combine(work, "failed-save");
        File.WriteAllBytes(path, Save(key));
        var doc = GtaVSaveDocument.Load(path, key);
        doc.Title = "Unsaved";
        var target = Directory.CreateDirectory(Path.Combine(work, "target-directory")).FullName;
        bool denied = false;
        try { doc.Save(target); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { denied = true; }
        Assert(denied);
        Assert(doc.HasChanges && doc.FilePath == path);
        Assert(!Directory.EnumerateFiles(work, "target-directory.*.tmp").Any());
        Assert(GtaVSaveDocument.Load(path, key).Title == "Original");
    });
    Check("Read limits reject oversized keys and files", () =>
    {
        var path = Path.Combine(work, "too-large");
        File.WriteAllBytes(path, new byte[1025]);
        Throws<SaveFormatException>(() => SgtaFile.ReadAllBytesLimited(path, 1024));
        Throws<SaveFormatException>(() => new KeyStore(path).Load());
        Assert(SgtaFile.ReadAllBytesLimited(path, 1025).Length == 1025);
    });
    Check("Unknown save versions are rejected", () =>
    {
        var bytes = Save(RandomNumberGenerator.GetBytes(32));
        Put(bytes, 0, 2);
        Throws<SaveFormatException>(() => SgtaFile.Read(bytes));
    });
    Check("Oversized saves are rejected before allocation or decryption", () =>
    {
        var path = Path.Combine(work, "oversized-save");
        using (var stream = File.Create(path)) stream.SetLength(SgtaFile.MaxFileBytes + 1);
        Throws<SaveFormatException>(() => GtaVSaveDocument.Load(path, RandomNumberGenerator.GetBytes(32)));
    });
    Check("Wrong keys are not installed; valid keys are verified and stored", () =>
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var path = Path.Combine(work, "key-sample");
        File.WriteAllBytes(path, Save(key));
        var store = new KeyStore(Path.Combine(work, "keys", "test.key"));
        Assert(!store.Import(RandomNumberGenerator.GetBytes(32), path).IsValid && !store.HasKey);
        Assert(store.Import(key, path).IsValid && store.Load().SequenceEqual(key));
    });
    Check("Truncated and overflowing blocks fail with format errors", () =>
    {
        foreach (int length in new[] { 0, 4, 7 })
        {
            var bytes = new byte[8 + length];
            "CHKS"u8.CopyTo(bytes);
            Put(bytes, 4, bytes.Length);
            Throws<SaveFormatException>(() => BlockContainer.Parse(bytes));
        }
        var overflow = new byte[24];
        "PSIN"u8.CopyTo(overflow);
        Put(overflow, 4, 16);
        "CHKS"u8.CopyTo(overflow.AsSpan(16));
        Put(overflow, 20, int.MaxValue);
        Throws<SaveFormatException>(() => BlockContainer.Parse(overflow));
    });
    Check("Backup restoration preserves both the backup and replaced file", () =>
    {
        var original = Save(RandomNumberGenerator.GetBytes(32));
        var replacement = Save(RandomNumberGenerator.GetBytes(32));
        var path = Path.Combine(work, "SGTA50000");
        File.WriteAllBytes(path, original);
        var backups = new BackupService(Path.Combine(work, "backups"));
        var backup = backups.Backup(path)!;
        File.WriteAllBytes(path, replacement);
        var previous = backups.Restore(backup, path)!;
        Assert(File.ReadAllBytes(backup).SequenceEqual(original));
        Assert(File.ReadAllBytes(path).SequenceEqual(original));
        Assert(File.ReadAllBytes(previous).SequenceEqual(replacement));
        Throws<SaveFormatException>(() => backups.Restore(backup, backup));
    });
    Check("Oversized backup metadata does not hide the backup", () =>
    {
        var path = Path.Combine(work, "metadata-source");
        File.WriteAllBytes(path, Save(RandomNumberGenerator.GetBytes(32)));
        var backups = new BackupService(Path.Combine(work, "metadata-backups"));
        var backup = backups.Backup(path)!;
        File.WriteAllText(backup + ".json", new string('x', 20_000));
        Assert(backups.Entries().Single().OriginalPath == null);
    });
    Check("PMAP integer overflows cannot create an out-of-bounds region", () =>
    {
        var (data, map, schema) = Schema();
        Put(map, 12, int.MaxValue);
        Put(map, 20, int.MaxValue);
        Throws<SaveFormatException>(() => PsoDocument.Load(Body(("PSIN", data), ("PMAP", map), ("PSCH", schema))));
    });
    Check("Truncated PSO headers and invalid enum counts are rejected", () =>
    {
        var (data, map, schema) = Schema();
        Throws<SaveFormatException>(() => PsoDocument.Load(Body(("PSIN", data), ("PMAP", new byte[1]), ("PSCH", schema))));
        Put(schema, 12, 0x01FFFFFF);
        Throws<SaveFormatException>(() => PsoDocument.Load(Body(("PSIN", data), ("PMAP", map), ("PSCH", schema))));
    });
    Check("Duplicate field hashes are rejected before feature dictionaries are built", () =>
    {
        var (data, map, schema) = Schema((PsoType.SInt, 0, 0u), (PsoType.SInt, 4, 0u));
        Put(schema, 36, 10); // Give the second field the first field's name hash.
        Throws<SaveFormatException>(() => PsoDocument.Load(Body(("PSIN", data), ("PMAP", map), ("PSCH", schema))));
    });
    Check("Truncated PSO values are skipped; out-of-bounds pointers are null", () =>
    {
        var (data, map, schema) = Schema((PsoType.SInt, 15, 0u));
        var pso = PsoDocument.Load(Body(("PSIN", data), ("PMAP", map), ("PSCH", schema)));
        Assert(pso.Root.Children.Count == 0);
        Assert(pso.ResolvePointer(-1) == null && pso.ResolvePointer(data.Length - 1) == null);
    });
    Check("Cyclic structures terminate without expanding an endless tree", () =>
    {
        var (data, map, schema) = Schema((PsoType.Structure, 0, 1u));
        var pso = PsoDocument.Load(Body(("PSIN", data), ("PMAP", map), ("PSCH", schema)));
        Assert(pso.Walk().Count() == 2);
    });
    Check("Valid PSO values stay editable and preserve neighboring bytes", () =>
    {
        var (data, map, schema) = Schema((PsoType.SInt, 0, 0u));
        data[8] = 99;
        var pso = PsoDocument.Load(Body(("PSIN", data), ("PMAP", map), ("PSCH", schema)));
        pso.Root.Children.Single().SetInt32(42);
        Assert(pso.Root.Children.Single().GetInt32() == 42 && pso.Data[8] == 99);
    });
    Check("Corrupted-checksum detection and repair preserve payload data", () =>
    {
        var body = Body(("PSIN", new byte[32]));
        body.Blocks[0].Data[4] = 123;
        Assert(!body.Verify().IsValid);
        var repaired = BlockContainer.Parse(body.Build());
        Assert(repaired.Verify().IsValid && repaired.Blocks[0].Data[4] == 123);
    });
    Check("Repeated schema records cannot bypass the allocation budget", () =>
    {
        var (data, map, source) = Schema(Enumerable.Repeat((PsoType.UByte, 0, 0u), 100).ToArray());
        const int count = 1001;
        int record = 4 + count * 8;
        var schema = new byte[record + source.Length - 12];
        Put(schema, 0, count);
        for (int i = 0; i < count; i++)
        {
            Put(schema, 4 + i * 8, i + 1);
            Put(schema, 8 + i * 8, record + 8);
        }
        source.AsSpan(12).CopyTo(schema.AsSpan(record));
        Throws<SaveFormatException>(() => PsoDocument.Load(Body(("PSIN", data), ("PMAP", map), ("PSCH", schema))));
    });
    Check("Malformed PSO mutations produce format errors instead of runtime exceptions", () =>
    {
        var random = new Random(20261016);
        for (int i = 0; i < 1000; i++)
        {
            var (data, map, schema) = Schema((PsoType.SInt, 0, 0u), (PsoType.Array, 4, 0u));
            var target = i % 2 == 0 ? map : schema;
            target[random.Next(target.Length)] = (byte)random.Next(256);
            try
            {
                var pso = PsoDocument.Load(Body(("PSIN", data), ("PMAP", map), ("PSCH", schema)));
                foreach (var node in pso.Walk()) _ = node.ValueText;
            }
            catch (SaveFormatException) { }
        }
    });
    Check("Only plain-digit SGTA5 names map to game slots", () =>
    {
        Assert(SaveSlots.IndexOf("SGTA50000") == 0 && SaveSlots.IndexOf("sgta50014") == 14);
        Assert(SaveSlots.IndexOf("SGTA50015") == SaveSlots.AutosaveIndex);
        foreach (var name in new[] { "SGTA5+001", "SGTA5 001", "SGTA5001 ", "SGTA5-001", "SGTA50016", "SGTA5000" })
            Assert(SaveSlots.IndexOf(name) == null);
    });
    Check("A vehicle look struct cut short by the end of the save is refused instead of read past", () =>
    {
        // An inline struct 4 bytes before the end of a 16-byte PSIN: far shorter than the look's fixed layout.
        var (data, map, schema) = Schema((PsoType.Structure, 12, 1u));
        var pso = PsoDocument.Load(Body(("PSIN", data), ("PMAP", map), ("PSCH", schema)));
        var look = pso.Root.Children.Single();
        Throws<SaveFormatException>(() => new VehicleLook(look, () => 0));
    });
    Check("Only integer fields count as whole numbers for model hashes and plate styles", () =>
    {
        var (data, map, schema) = Schema((PsoType.Float, 0, 0u), (PsoType.SInt, 4, 0u), (PsoType.Bool, 8, 0u), (PsoType.UByte, 9, 0u));
        var pso = PsoDocument.Load(Body(("PSIN", data), ("PMAP", map), ("PSCH", schema)));
        Assert(pso.Root.Children.Select(c => c.IsWholeNumber).SequenceEqual([false, true, false, true]));
    });
    Check("Undoing a mission change restores its order, time, score and stat exactly", () =>
    {
        var (pso, stats) = StorySave();
        foreach (bool useStats in new[] { true, false })
        {
            var missions = StoryMissions.Load(pso, useStats ? stats : null, null);
            var before = (Save: pso.Data.ToArray(), Heist: stats.GetInt("FL_CO_JH2A"), Prologue: stats.GetInt("FL_CO_PRO1"));
            foreach (var code in new[] { "PRO1", "JH2", "ARM1" })
            {
                var mission = missions.Single(m => m.Code == code);
                var undo = missions.CaptureState(mission);
                missions.SetCompleted(mission, !mission.Completed);
                Assert(!pso.Data.SequenceEqual(before.Save));
                undo();
                Assert(pso.Data.SequenceEqual(before.Save));
                Assert(stats.GetInt("FL_CO_JH2A") == before.Heist && stats.GetInt("FL_CO_PRO1") == before.Prologue);
            }
        }
    });
    Check("Clearing the Jewel Store Job clears its stat even after picking the other approach", () =>
    {
        var (pso, stats) = StorySave();
        var missions = StoryMissions.Load(pso, stats, null);
        Assert(missions.Selected(StoryChoice.JewelStore) == 'A' && stats.GetInt("FL_CO_JH2A") == 2);
        missions.Select(StoryChoice.JewelStore, 'B');
        var heist = missions.Single(m => m.Code == "JH2");
        missions.SetCompleted(heist, false);
        Assert(stats.GetInt("FL_CO_JH2A") == 0 && stats.GetInt("FL_CO_JH2B") == 0);
        missions.SetCompleted(heist, true);
        Assert(stats.GetInt("FL_CO_JH2A") == 0 && stats.GetInt("FL_CO_JH2B") > 0);
    });
    Check("Undoing a Strangers and Freaks change restores the record exactly", () =>
    {
        var (pso, _) = StorySave();
        var strangers = StrangersAndFreaks.Load(pso, null);
        var before = pso.Data.ToArray();
        foreach (var mission in strangers.Take(2))
        {
            var undo = strangers.CaptureState(mission);
            strangers.SetCompleted(mission, !mission.Completed);
            Assert(!pso.Data.SequenceEqual(before));
            undo();
            Assert(pso.Data.SequenceEqual(before));
        }
    });
    Check("Undoing a parked vehicle restores the space exactly, whatever was parked since", () =>
    {
        var (pso, slot) = GarageSave();
        Assert(GarageSlot.HasLayout(pso.Root));
        var undoToEmpty = slot.CaptureState();
        var empty = pso.Data.ToArray();
        slot.Place(VehicleCatalog.RoadVehicles[0], VehicleColour.All[3]);
        slot.PlateText = "FIRST";
        // As after a save: what's there now is the new starting point.
        var undoToFirst = slot.CaptureState();
        var first = pso.Data.ToArray();
        slot.Place(VehicleCatalog.RoadVehicles[5], VehicleColour.All[0]);
        Assert(!pso.Data.SequenceEqual(first));
        undoToFirst();
        Assert(pso.Data.SequenceEqual(first) && slot.PlateText == "FIRST" && !slot.IsEmpty);
        slot.Clear();
        undoToFirst();
        Assert(pso.Data.SequenceEqual(first));
        undoToEmpty();
        Assert(pso.Data.SequenceEqual(empty) && slot.IsEmpty);
    });
    Check("Undoing a weapon change keeps attachments and ammo", () =>
    {
        var pso = Tree(20, new StructDef(1, 20, Enumerable.Range(0, 5).Select(i => new FieldDef((uint)(10 + i), PsoType.SInt, i * 4)).ToArray()));
        var info = WeaponCatalog.All.Single(w => w.Id == "WEAPON_PISTOL");
        var weapon = new CharacterWeapon("Michael", info, pso.Root.Children);
        weapon.Give();
        weapon.Ammo = 120;
        weapon.Tint = 2;
        weapon.SetAttachment(weapon.Attachments[3], true);
        pso.Root.Children[2].SetInt32(pso.Root.Children[2].GetInt32() | 1); // a bit the game keeps for itself
        var before = pso.Data.ToArray();
        var undo = weapon.CaptureState();
        weapon.Remove();
        undo();
        Assert(pso.Data.SequenceEqual(before));
        // Only the ammo changed: a tint picked since then stays.
        weapon.Ammo = 5;
        weapon.Tint = 4;
        undo();
        Assert(weapon.Ammo == 120 && weapon.Tint == 4);
    });
    Check("Undoing a business sale restores the purchase time", () =>
    {
        const uint owner = 0xBE27B286, state = 0xAD21F043, time = 0x9EECB4A5;
        var pso = Tree(16, new StructDef(1, 16, new(owner, PsoType.SInt, 0), new(state, PsoType.SInt, 4), new(time, PsoType.SInt, 8), new(5, PsoType.SInt, 12)));
        var nodes = pso.Root.Children;
        foreach (var (node, value) in nodes.Zip(new[] { 1, 7, 1234, 9999 })) node.SetInt32(value);
        var before = pso.Data.ToArray();
        var business = new Property("Bar", "Bar", 1, pso.Root, nodes[3]);
        var undo = business.CaptureState();
        business.OwnerIndex = null;
        business.OwnerIndex = 2;
        undo();
        Assert(pso.Data.SequenceEqual(before));
    });
    Check("Backups of files with dots in their name keep their own date", () =>
    {
        var path = Path.Combine(work, "my.old.save");
        File.WriteAllBytes(path, Save(RandomNumberGenerator.GetBytes(32)));
        File.SetLastWriteTime(path, new DateTime(2020, 1, 2));
        var backups = new BackupService(Path.Combine(work, "dotted-backups"));
        backups.Backup(path);
        Assert(backups.Entries().Single().Created > DateTime.Now.AddMinutes(-5));
    });
}
finally { Directory.Delete(work, recursive: true); }
Console.WriteLine($"{passed} passed, {failed} failed.");
return failed == 0 ? 0 : 1;

void Check(string name, Action action)
{
    try { action(); passed++; Console.WriteLine("PASS " + name); }
    catch (Exception ex) { failed++; Console.Error.WriteLine($"FAIL {name}: {ex}"); }
}
static void Assert(bool condition) { if (!condition) throw new Exception("Assertion failed."); }
static void Throws<T>(Action action) where T : Exception
{
    try { action(); } catch (T) { return; }
    throw new Exception($"Expected {typeof(T).Name}.");
}
static void Put(byte[] bytes, int offset, int value) => BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(offset), value);
static BlockContainer Body(params (string Id, byte[] Data)[] blocks)
{
    using var stream = new MemoryStream();
    foreach (var (id, data) in blocks.Append(("CHKS", new byte[12])))
    {
        stream.Write(Encoding.ASCII.GetBytes(id));
        var size = new byte[4];
        Put(size, 0, data.Length + 8);
        stream.Write(size);
        stream.Write(data);
    }
    var body = BlockContainer.Parse(stream.ToArray());
    return BlockContainer.Parse(body.Build());
}
static byte[] Save(byte[] key) => new SgtaFile
{
    Version = 1, Title = "Original", EncryptedBody = SaveCrypto.Encrypt(Body(("PSIN", new byte[64])).Build(), key)
}.Write();
static (byte[] Data, byte[] Map, byte[] Schema) Schema(params (PsoType Type, int Offset, uint Reference)[] fields)
{
    var map = new byte[24];
    Put(map, 0, 1);
    BinaryPrimitives.WriteUInt16BigEndian(map.AsSpan(4), 1);
    Put(map, 8, 1);
    Put(map, 12, 8);
    Put(map, 20, 16);
    var schema = new byte[24 + fields.Length * 12];
    Put(schema, 0, 1);
    Put(schema, 4, 1);
    Put(schema, 8, 20); // Offsets include the section header.
    Put(schema, 12, fields.Length);
    Put(schema, 16, 16);
    for (int i = 0; i < fields.Length; i++)
    {
        int at = 24 + i * 12;
        Put(schema, at, 10 + i);
        schema[at + 4] = (byte)fields[i].Type;
        BinaryPrimitives.WriteUInt16BigEndian(schema.AsSpan(at + 6), (ushort)fields[i].Offset);
        BinaryPrimitives.WriteUInt32BigEndian(schema.AsSpan(at + 8), fields[i].Reference);
    }
    return (new byte[16], map, schema);
}

// A PSO tree of nested structs: the first one is the root, and all of the data is one block.
static PsoDocument Tree(int size, params StructDef[] structs)
{
    var map = new byte[24];
    Put(map, 0, 1);
    BinaryPrimitives.WriteUInt16BigEndian(map.AsSpan(4), 1);
    Put(map, 8, (int)structs[0].Hash);
    Put(map, 12, 8);
    Put(map, 20, size);
    var schema = new byte[4 + structs.Sum(s => 8 + 12 + 12 * s.Fields.Length)];
    Put(schema, 0, structs.Length);
    int at = 4 + 8 * structs.Length;
    for (int i = 0; i < structs.Length; i++)
    {
        Put(schema, 4 + 8 * i, (int)structs[i].Hash);
        Put(schema, 8 + 8 * i, at + 8);
        Put(schema, at, structs[i].Fields.Length);
        Put(schema, at + 4, structs[i].Length);
        at += 12;
        foreach (var f in structs[i].Fields)
        {
            Put(schema, at, unchecked((int)f.Name));
            schema[at + 4] = (byte)f.Type;
            schema[at + 5] = f.Subtype;
            BinaryPrimitives.WriteUInt16BigEndian(schema.AsSpan(at + 6), (ushort)f.Offset);
            Put(schema, at + 8, unchecked((int)f.Reference));
            at += 12;
        }
    }
    return PsoDocument.Load(Body(("PSIN", new byte[size]), ("PMAP", map), ("PSCH", schema)));
}

// The mission records of a story in progress: the Prologue, the Smart Jewel Store approach and one stranger done.
static (PsoDocument Pso, StatStore Stats) StorySave()
{
    const int strangersAt = 2408;
    var record = Enumerable.Range(0, 6).Select(i => new FieldDef((uint)(20 + i), i < 5 ? PsoType.SInt : PsoType.Float, i * 4)).ToArray();
    static FieldDef[] Records(uint name, int count, int at) =>
        [new(0x100, PsoType.Structure, 0, 7), new(name, PsoType.Array, at, (uint)count << 16, 1)];
    var pso = Tree(strangersAt + 63 * 24,
        new StructDef(1, 4000, new FieldDef(0x4B041FD7, PsoType.Structure, 0, 2)),
        new StructDef(2, 4000, new FieldDef(0x77714C97, PsoType.Structure, 0, 3)),
        new StructDef(3, 4000, new FieldDef(0x412DDFE6, PsoType.Structure, 0, 4)),
        new StructDef(4, 4000, [.. Records(0xA2A52C6E, 63, strangersAt), new(0x2FC0B451, PsoType.Structure, 0, 5),
            new(0x83B9CA30, PsoType.Structure, 2400, 6), new(0x91D94BB8, PsoType.SInt, 2404)]),
        new StructDef(5, 2400, Records(0x739B7568, 100, 0)),
        new StructDef(6, 4, new FieldDef(0xFAA57378, PsoType.SInt, 0)),
        new StructDef(7, 24, record));
    void Done(int at, int order, int doneField)
    {
        Put(pso.Data, at + 4 * doneField, 1);
        Put(pso.Data, at + 12, order);
        Put(pso.Data, at + 16, 777);
        BinaryPrimitives.WriteSingleBigEndian(pso.Data.AsSpan(at + 20), 87.5f);
    }
    for (int i = 0; i < 100; i++) Put(pso.Data, i * 24 + 12, -1);
    for (int i = 0; i < 63; i++) Put(pso.Data, strangersAt + i * 24 + 12, -1);
    Done(53 * 24, 0, 0);           // Prologue
    Done(87 * 24, 1, 0);           // Bugstars Equipment (Smart)
    Done(90 * 24, 2, 0);           // The Jewel Store Job
    Done(strangersAt, 3, 1);
    Put(pso.Data, strangersAt, 63);
    Put(pso.Data, 2400, 3);
    Put(pso.Data, 2404, 1);

    static byte[] Table(int stride, string anchor, params (string Name, int Value)[] entries)
    {
        var rows = entries.Append((anchor, 0)).Concat(Enumerable.Range(0, 20).Select(i => ($"FILLER_{i}", 0)))
            .Select(e => (Hash: GtaHash.Joaat(e.Item1), Value: e.Item2)).OrderBy(e => e.Hash).ToList();
        var table = new byte[rows.Count * stride + 16];
        for (int i = 0; i < rows.Count; i++)
        {
            Put(table, 8 + i * stride, unchecked((int)rows[i].Hash));
            Put(table, 8 + i * stride + stride - 4, rows[i].Value);
        }
        return table;
    }
    var stats = StatStore.Load(Body(("PSIN", [
        .. Table(8, "SP0_TOTAL_CASH", ("FL_CO_PRO1", 1), ("FL_CO_JHP1A", 1), ("FL_CO_JH2A", 2), ("FL_CO_JH2B", 0), ("FL_CO_ARM1", 0)),
        .. Table(8, "TOTAL_PROGRESS_MADE"), .. Table(12, "SP0_TOTAL_PLAYING_TIME")])));
    return (pso, stats);
}

// One empty parking space, with the fields the game's garage entries have.
static (PsoDocument Pso, GarageSlot Slot) GarageSave()
{
    const PsoType I = PsoType.SInt, F = PsoType.Float, B = PsoType.UByte;
    var pso = Tree(256,
        new StructDef(1, 256, new(0xDC34682B, F, 0), new(0x5D62EA92, F, 4), new(0x48A1C110, F, 8), new(0x55F7497A, PsoType.UInt, 12),
            new(0x084DB6A8, I, 16), new(0xE86E76CE, I, 20), new(0x4C2AA15F, I, 24), new(0xA8F45122, I, 28), new(0x6531DDC5, PsoType.Bool, 32),
            new(0x23D3A43F, PsoType.Bool, 33), new(0x168E3FEC, PsoType.SByte, 34), new(0x2EFCB9E1, I, 36), new(0xFB0454C0, I, 40),
            new(0xCFF74A31, PsoType.Structure, 112, 2)),
        new StructDef(2, 64, new(0x143A8221, B, 27), new(0x88466A37, B, 28), new(0x7EEF5789, B, 29), new(0x6BE0316B, B, 30),
            new(0xE3114EBD, B, 33), new(0xF822F8D8, B, 34), new(0x90BCAA11, B, 35), new(0xE2E82803, B, 40), new(0xA2E90C68, B, 41),
            new(0x87A334CC, PsoType.UShort, 42), new(0x8EA846D0, B, 26)));
    return (pso, new GarageSlot("Garage", "Michael", 1, pso.Root, (1.5f, 2.5f, 3.5f, -90, 40)));
}

sealed record FieldDef(uint Name, PsoType Type, int Offset, uint Reference = 0, byte Subtype = 0);
sealed record StructDef(uint Hash, int Length, params FieldDef[] Fields);
