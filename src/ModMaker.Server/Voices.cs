using LSLib.LS;
using LSLib.LS.Enums;

namespace ModMaker;

/// <summary>
/// A voice this mod adds to character creation: a copy of one of the game's player voices in which some
/// lines are replaced by the modder's own recordings. Lines without a recording keep the game's sound.
/// </summary>
public class ModVoice
{
    /// <summary>The voice's UUID in game. Never changes, so saves keep working.</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string DisplayName { get; set; } = "New Voice";
    public string NameHandle { get; set; } = Handles.New();
    /// <summary>The game voice it starts from (the UUID of its entry in the game's voice list).</summary>
    public string BaseVoiceId { get; set; } = "";
    /// <summary>The speaker the recordings belong to. Never changes.</summary>
    public string SpeakerId { get; set; } = Guid.NewGuid().ToString();
    /// <summary>The lines that have a recording of their own: text handle -> the recording.</summary>
    public Dictionary<string, ModVoiceLine> Lines { get; set; } = new();
    /// <summary>Whether the mod has a spell that switches the character who casts it to this voice (Script Extender).</summary>
    public bool Spell { get; set; } = true;
    /// <summary>
    /// Also put the recordings into the game voice this one starts from, so every character with that game
    /// voice says them without choosing anything.
    /// </summary>
    public bool ReplaceBase { get; set; }
}

public class ModVoiceLine
{
    public float Seconds { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public record GameVoice(string Id, string Name, int BodyType, string SpeakerId, string TableId);

/// <summary>One line a voice can say: what it says, what kind of line it is, and how long the game's sound is.</summary>
public record GameVoiceLine(string Handle, string Text, string Kind, float Seconds, bool Spell, string? Meaning = null, string? Spells = null);

public partial class GameData
{
    private const string VoiceMetaPak = "Data/Localization/VoiceMeta.pak";
    private PakFile? _voiceMeta;
    private readonly Dictionary<string, List<GameVoiceLine>> _voiceLines = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The player voices character creation offers (the game's own and installed mods').</summary>
    public List<GameVoice> Voices()
    {
        var voices = new Dictionary<string, GameVoice>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in DefinitionNodes("Voices/Voices.lsx", "Voice"))
        {
            var id = node.Str("UUID");
            var speaker = node.Str("SpeakerUUID");
            var table = node.Str("TableUUID");
            if (id == null || speaker == null || table == null) continue;
            // Entries with a tag are the same voices with another line table (for origin characters); the
            // ones without are what character creation lists.
            if (node.Kids("Tags").Any()) continue;
            var handle = node.Str("DisplayName");
            var name = handle != null && Loca.TryGetValue(handle, out var text) && text.Length > 0 ? StripTags(text) : "Voice";
            voices[id] = new GameVoice(id, name, int.TryParse(node.Str("BodyType"), out var body) ? body : 0, speaker, table);
        }
        return voices.Values.OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ThenBy(v => v.BodyType).ToList();
    }

    /// <summary>What is known about a line said while casting: what it means, and which spells are cast with it.</summary>
    public record SpellLine(string Meaning, string Spells);
    private Dictionary<string, SpellLine>? _spellLines;

    /// <summary>
    /// The lines said while casting a spell. The game keeps them in its spell-incantation dialogs, one entry per
    /// incantation with a name such as SpellVocal_Gen_Damage_Lightning_L0 or SpellVocal_SplDesc_Knock_L1to3. A
    /// spell names its own incantation (VocalComponentSound) or gets the general one for what it does, its
    /// damage type and its level; that pairing is worked out here the same way, as closely as the data shows.
    /// </summary>
    private Dictionary<string, SpellLine> SpellLines()
    {
        lock (_lock)
        {
            if (_spellLines != null) return _spellLines;
        }
        // incantation name -> its lines and meaning
        var entries = new Dictionary<string, (List<string> Handles, string Meaning)>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in Files.Find(p => p.Contains("/Story/Dialogs/", StringComparison.OrdinalIgnoreCase) && p.Contains("SpellVocalComponent", StringComparison.OrdinalIgnoreCase)
                                             && p.EndsWith(".lsj", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(Files.ReadAllText(path));
                var nodes = doc.RootElement.GetProperty("save").GetProperty("regions").GetProperty("dialog").GetProperty("nodes")[0].GetProperty("node");
                foreach (var node in nodes.EnumerateArray())
                {
                    string name = "", meaning = "";
                    if (node.TryGetProperty("editorData", out var editor) && editor.GetArrayLength() > 0 && editor[0].TryGetProperty("data", out var data))
                        foreach (var pair in data.EnumerateArray())
                        {
                            var key = pair.GetProperty("key").GetProperty("value").GetString();
                            var val = pair.GetProperty("val").GetProperty("value").GetString() ?? "";
                            if (key == "logicalname") name = val;
                            else if (key == "NodeContext") meaning = val;
                        }
                    var handles = new List<string>();
                    if (node.TryGetProperty("TaggedTexts", out var tagged) && tagged.GetArrayLength() > 0 && tagged[0].TryGetProperty("TaggedText", out var texts))
                        foreach (var text in texts.EnumerateArray())
                            if (text.TryGetProperty("TagTexts", out var groups))
                                foreach (var group in groups.EnumerateArray())
                                    if (group.TryGetProperty("TagText", out var lines))
                                        foreach (var line in lines.EnumerateArray())
                                            if (line.TryGetProperty("TagText", out var tt) && tt.TryGetProperty("handle", out var h) && h.GetString() is { Length: > 0 } handle)
                                                handles.Add(handle);
                    if (handles.Count == 0) continue;
                    if (name.Length == 0) name = Path.GetFileNameWithoutExtension(path) + "#" + entries.Count;
                    entries[name] = (handles, meaning);
                }
            }
            catch (Exception e) { Console.Error.WriteLine($"Skipping unreadable {path}: {e.Message}"); }
        }

        // incantation name -> the spells cast with it
        var spellsOf = new Dictionary<string, SortedSet<string>>(StringComparer.OrdinalIgnoreCase);
        static string Bucket(int level) => level <= 0 ? "L0" : level <= 3 ? "L1to3" : "L4to5";
        string? Pick(string stem, int level)
        {
            // the entry for this level, else the nearest one there is
            foreach (var bucket in new[] { Bucket(level), "L1to3", "L0", "L4to5" })
                if (entries.ContainsKey(stem + "_" + bucket)) return stem + "_" + bucket;
            return null;
        }
        var stats = SpellStats;
        foreach (var e in stats.Ordered)
        {
            if (stats.Resolve(e, "SpellFlags")?.Contains("HasVerbalComponent", StringComparison.OrdinalIgnoreCase) != true) continue;
            var display = StatText(stats, e, "DisplayName");
            if (display.Length == 0) continue;
            int.TryParse(stats.Resolve(e, "Level"), out var level);
            string? entry = null;
            var own = stats.Resolve(e, "VocalComponentSound") ?? "";
            var named = System.Text.RegularExpressions.Regex.Match(own, @"^Vocal_Comp\w+?_(\w+)$");
            if (named.Success) entry = Pick("SpellVocal_SplDesc_" + named.Groups[1].Value, level);
            if (entry == null)
            {
                var intent = stats.Resolve(e, "VerbalIntent") ?? "";
                if (intent.Equals("Damage", StringComparison.OrdinalIgnoreCase))
                {
                    var all = string.Join(";", new[] { "SpellSuccess", "SpellProperties", "SpellFail", "TooltipDamageList" }.Select(k => stats.Resolve(e, k) ?? ""));
                    var damage = System.Text.RegularExpressions.Regex.Match(all, @"DealDamage\([^;]*?,\s*(Acid|Bludgeoning|Cold|Fire|Force|Lightning|Necrotic|Piercing|Poison|Psychic|Radiant|Slashing|Thunder)\b");
                    entry = (damage.Success ? Pick("SpellVocal_Gen_Damage_" + damage.Groups[1].Value, level) : null) ?? Pick("SpellVocal_Gen_Damage_General", level);
                }
                else if (intent.Length > 0) entry = Pick("SpellVocal_Gen_" + intent, level);
            }
            if (entry == null) continue;
            if (!spellsOf.TryGetValue(entry, out var set)) spellsOf[entry] = set = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            set.Add(display);
        }

        var result = new Dictionary<string, SpellLine>(StringComparer.Ordinal);
        foreach (var (name, entry) in entries)
        {
            var line = new SpellLine(entry.Meaning, spellsOf.TryGetValue(name, out var set) ? string.Join(", ", set) : "");
            foreach (var handle in entry.Handles) result[handle] = line;
        }
        lock (_lock) return _spellLines = result;
    }

    private static string SpeakerFile(string speakerId) =>
        $"Mods/Gustav/Localization/English/Soundbanks/{Guid.Parse(speakerId):N}.lsf";

    /// <summary>The game's table of a speaker's lines (line -> sound file, length, kind), as the game stores it.</summary>
    public Resource? VoiceMeta(string speakerId)
    {
        lock (_lock)
        {
            var bytes = _source.Bytes();
            if (_voiceMeta == null)
            {
                if (!bytes.Exists(VoiceMetaPak)) return null;
                _voiceMeta = PakFile.Open(bytes, VoiceMetaPak);
            }
            var name = SpeakerFile(speakerId);
            var file = _voiceMeta.Files.FirstOrDefault(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && !f.IsDeletion);
            if (file == null) return null;
            using var ms = new MemoryStream(file.Read());
            return ResourceUtils.LoadResource(ms, ResourceFormat.LSF, ResourceLoadParameters.FromGameVersion(Game.BaldursGate3));
        }
    }

    /// <summary>Every line a speaker has a sound for, with its English text.</summary>
    public List<GameVoiceLine> VoiceLines(string speakerId)
    {
        lock (_lock)
        {
            if (_voiceLines.TryGetValue(speakerId, out var known)) return known;
        }
        var lines = new List<GameVoiceLine>();
        var meta = VoiceMeta(speakerId);
        if (meta != null)
        {
            var loca = Loca;
            var spells = SpellLines();
            foreach (var region in meta.Regions.Values)
                foreach (var line in region.Descendants("VoiceTextMetaData"))
                {
                    var handle = line.Str("MapKey");
                    var value = line.Kids("MapValue").FirstOrDefault();
                    if (handle == null || value == null) continue;
                    var text = loca.TryGetValue(handle, out var t) ? StripTags(t) : "";
                    float.TryParse(value.Str("Length"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var seconds);
                    lines.Add(spells.TryGetValue(handle, out var spell)
                        ? new GameVoiceLine(handle, text, value.Str("Priority") ?? "", seconds, true, spell.Meaning, spell.Spells)
                        : new GameVoiceLine(handle, text, value.Str("Priority") ?? "", seconds, false));
                }
        }
        lines = lines.OrderBy(l => l.Text.Length == 0).ThenBy(l => l.Text, StringComparer.OrdinalIgnoreCase).ToList();
        lock (_lock) _voiceLines[speakerId] = lines;
        return lines;
    }
}

/// <summary>Recordings: checking what the page sends, and writing the sound file the game plays.</summary>
public static class VoiceAudio
{
    public record Wave(int Rate, short[] Samples)
    {
        public float Seconds => Rate > 0 ? Samples.Length / (float)Rate : 0;
    }

    public static string RecordingPath(string projectDir, ModVoice voice, string handle) =>
        Path.Combine(projectDir, "voices", voice.Id, handle + ".wav");

    public static bool IsHandle(string handle) =>
        handle.Length is > 8 and < 60 && handle[0] == 'h' && handle.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'z');

    /// <summary>Reads a WAV file of plain 16-bit sound and makes it one channel.</summary>
    public static Wave ReadWav(byte[] wav)
    {
        if (wav.Length < 44 || wav[0] != 'R' || wav[1] != 'I' || wav[2] != 'F' || wav[3] != 'F' || wav[8] != 'W' || wav[9] != 'A' || wav[10] != 'V' || wav[11] != 'E')
            throw new UserError("That is not a sound the mod maker can read. Record again, or import an MP3 or WAV file.");
        int channels = 0, rate = 0, bits = 0, format = 0;
        byte[]? data = null;
        for (var at = 12; at + 8 <= wav.Length;)
        {
            var id = System.Text.Encoding.ASCII.GetString(wav, at, 4);
            var size = (int)Math.Min(BitConverter.ToUInt32(wav, at + 4), (uint)(wav.Length - at - 8));
            if (id == "fmt " && size >= 16)
            {
                format = BitConverter.ToUInt16(wav, at + 8);
                channels = BitConverter.ToUInt16(wav, at + 10);
                rate = BitConverter.ToInt32(wav, at + 12);
                bits = BitConverter.ToUInt16(wav, at + 22);
            }
            else if (id == "data") data = wav.AsSpan(at + 8, size).ToArray();
            at += 8 + size + (size & 1);
        }
        if (data == null || format != 1 || bits != 16 || channels is < 1 or > 2 || rate is < 8000 or > 96000)
            throw new UserError("The sound has to be plain 16-bit sound with one or two channels.");
        var frames = data.Length / (2 * channels);
        var samples = new short[frames];
        for (var i = 0; i < frames; i++)
        {
            var sum = 0;
            for (var c = 0; c < channels; c++) sum += BitConverter.ToInt16(data, (i * channels + c) * 2);
            samples[i] = (short)(sum / channels);
        }
        if (samples.Length < rate / 20) throw new UserError("The recording is empty or too short to hear.");
        if (samples.Length > rate * 120) throw new UserError("The recording is longer than two minutes. A line has to be shorter.");
        return new Wave(rate, samples);
    }

    public static byte[] ToWav(Wave wave)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        var bytes = wave.Samples.Length * 2;
        w.Write("RIFF"u8); w.Write(36 + bytes); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((ushort)1); w.Write((ushort)1); w.Write(wave.Rate); w.Write(wave.Rate * 2); w.Write((ushort)2); w.Write((ushort)16);
        w.Write("data"u8); w.Write(bytes);
        foreach (var s in wave.Samples) w.Write(s);
        w.Flush();
        return ms.ToArray();
    }

    /// <summary>
    /// The game's sound file (.wem) with the sound stored plain, not compressed: the game's sound system reads
    /// that as well as its own compressed kind, and it needs no outside tool to make.
    /// </summary>
    public static byte[] ToWem(Wave wave)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        var bytes = wave.Samples.Length * 2;
        w.Write("RIFF"u8); w.Write(4 + 8 + 24 + 8 + bytes); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(24);
        w.Write((ushort)0xFFFE);          // the sound system's mark for plain sound
        w.Write((ushort)1);               // one channel
        w.Write(wave.Rate);
        w.Write(wave.Rate * 2);
        w.Write((ushort)2);
        w.Write((ushort)16);
        w.Write((ushort)6);               // six more bytes follow
        w.Write((ushort)0);
        w.Write(0x4101u);                 // one channel, standard layout, front centre
        w.Write("data"u8); w.Write(bytes);
        foreach (var s in wave.Samples) w.Write(s);
        w.Flush();
        return ms.ToArray();
    }
}

public partial class ModBuilder
{
    /// <summary>
    /// The mod's voices: an entry in the voice list, the speaker's table of lines (a copy of the base voice's,
    /// so every line it has no recording for still plays the game's sound), and the recordings themselves.
    /// </summary>
    private void WriteVoices(ModProject project, Func<string[], string> outPath, List<LocalizedText> loca,
        ResourceConversionParameters conversion, List<string> warnings)
    {
        if (project.Voices.Count == 0) return;
        var f = project.Folder;
        var projectDir = _projects.ProjectDir(project);
        var stock = _game.Voices();
        var list = NewResource("Voices", out var root, "root");
        var written = new List<ModVoice>();
        foreach (var voice in project.Voices)
        {
            var from = stock.FirstOrDefault(v => v.Id.Equals(voice.BaseVoiceId, StringComparison.OrdinalIgnoreCase));
            var meta = from == null ? null : _game.VoiceMeta(from.SpeakerId);
            if (from == null || meta == null)
            {
                warnings.Add($"The voice “{voice.DisplayName}” was left out: the game voice it starts from was not found.");
                continue;
            }
            var speaker = Guid.Parse(voice.SpeakerId).ToString("N");
            var recorded = 0;
            foreach (var region in meta.Regions.Values)
            {
                foreach (var who in region.Descendants("VoiceSpeakerMetaData").ToList())
                    Set(who, "MapKey", who.Attributes["MapKey"].Type, who.Attributes["MapKey"].Type == AttributeType.UUID ? NodeExtensions.ParseGuid(voice.SpeakerId) : voice.SpeakerId);
                foreach (var line in region.Descendants("VoiceTextMetaData").ToList())
                {
                    var handle = line.Str("MapKey");
                    var value = line.Kids("MapValue").FirstOrDefault();
                    if (handle == null || value == null || !voice.Lines.ContainsKey(handle)) continue;
                    var wavPath = VoiceAudio.RecordingPath(projectDir, voice, handle);
                    if (!File.Exists(wavPath)) continue;
                    var wave = VoiceAudio.ReadWav(File.ReadAllBytes(wavPath));
                    var name = $"v{speaker}_{handle}.wem";
                    var target = outPath(new[] { "Mods", f, "Localization", "English", "Soundbanks", name });
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.WriteAllBytes(target, VoiceAudio.ToWem(wave));
                    SetText(value, "Codec", "PCM");
                    SetText(value, "Source", name);
                    Set(value, "Length", value.Attributes["Length"].Type, wave.Seconds);
                    recorded++;
                }
            }
            var metaPath = outPath(new[] { "Mods", f, "Localization", "English", "Soundbanks", speaker + ".lsf" });
            Directory.CreateDirectory(Path.GetDirectoryName(metaPath)!);
            ResourceUtils.SaveResource(meta, metaPath, conversion);
            // The same table and sounds once more in the folder the game's own voices are in. In a first test in
            // game (2026-11-24) the character carried this speaker, yet the game played none of its lines from the
            // mod's own folder; the game's own folder is the one place it is known to read.
            {
                var ownDir = Path.GetDirectoryName(metaPath)!;
                var gameDir = Path.GetDirectoryName(outPath(new[] { "Mods", "Gustav", "Localization", "English", "Soundbanks", speaker + ".lsf" }))!;
                Directory.CreateDirectory(gameDir);
                File.Copy(metaPath, Path.Combine(gameDir, speaker + ".lsf"), true);
                foreach (var wem in Directory.EnumerateFiles(ownDir, $"v{speaker}_*.wem"))
                    File.Copy(wem, Path.Combine(gameDir, Path.GetFileName(wem)), true);
            }

            if (voice.ReplaceBase && _game.VoiceMeta(from.SpeakerId) is { } baseMeta)
            {
                // The game voice's own table and sound folder, replaced by path: the plainest kind of override.
                var stockSpeaker = Guid.Parse(from.SpeakerId).ToString("N");
                foreach (var region in baseMeta.Regions.Values)
                    foreach (var line in region.Descendants("VoiceTextMetaData").ToList())
                    {
                        var handle = line.Str("MapKey");
                        var value = line.Kids("MapValue").FirstOrDefault();
                        if (handle == null || value == null || !voice.Lines.ContainsKey(handle)) continue;
                        var made = outPath(new[] { "Mods", f, "Localization", "English", "Soundbanks", $"v{speaker}_{handle}.wem" });
                        if (!File.Exists(made)) continue;
                        var name = $"v{stockSpeaker}_{handle}_{speaker[..8]}.wem";
                        var copy = outPath(new[] { "Mods", "Gustav", "Localization", "English", "Soundbanks", name });
                        Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                        File.Copy(made, copy, true);
                        SetText(value, "Codec", "PCM");
                        SetText(value, "Source", name);
                        Set(value, "Length", value.Attributes["Length"].Type, voice.Lines[handle].Seconds);
                    }
                var basePath = outPath(new[] { "Mods", "Gustav", "Localization", "English", "Soundbanks", stockSpeaker + ".lsf" });
                Directory.CreateDirectory(Path.GetDirectoryName(basePath)!);
                ResourceUtils.SaveResource(baseMeta, basePath, conversion);
                warnings.Add($"“{voice.DisplayName}” also replaces its recorded lines in {from.Name} itself: every character with {from.Name} says them, and another mod that changes {from.Name} would clash with this one.");
            }

            var node = new Node { Name = "Voice" };
            Set(node, "BodyType", AttributeType.Byte, (byte)from.BodyType);
            Set(node, "DisplayName", AttributeType.TranslatedString, new TranslatedString { Handle = voice.NameHandle, Version = 1 });
            Set(node, "SpeakerUUID", AttributeType.UUID, NodeExtensions.ParseGuid(voice.SpeakerId));
            Set(node, "TableUUID", AttributeType.UUID, NodeExtensions.ParseGuid(from.TableId));
            Set(node, "UUID", AttributeType.UUID, NodeExtensions.ParseGuid(voice.Id));
            Add(root, node);
            loca.Add(new LocalizedText { Key = voice.NameHandle, Version = 1, Text = voice.DisplayName });
            written.Add(voice);
            if (recorded == 0)
                warnings.Add($"The voice “{voice.DisplayName}” has no recordings yet, so it sounds the same as {from.Name}.");
        }
        if (written.Count > 0) ResourceUtils.SaveResource(list, outPath(new[] { "Public", f, "Voices", "Voices.lsx" }), conversion);
        WriteVoiceSpells(project, written, outPath, loca, warnings);
    }
}
