using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using LSLib.LS;

namespace ModMaker;

// Hearing the game's own recording of a line. The game stores its voice lines in the Wwise sound system's
// compressed format, which nothing in Windows or the browser can play; the free vgmstream decoder can. The
// mod maker fetches it only when the user asks for it on the Voices tab.

public static class SoundTool
{
    public const string Source = "https://github.com/vgmstream/vgmstream/releases/latest/download/vgmstream-win64.zip";
    private static string Dir => Path.Combine(SettingsStore.CacheDir, "tools", "vgmstream");
    private static string Exe => Path.Combine(Dir, "vgmstream-cli.exe");
    private static readonly SemaphoreSlim One = new(1, 1);

    public static bool Installed => File.Exists(Exe);

    public static async Task Install()
    {
        await One.WaitAsync();
        try
        {
            if (Installed) return;
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("BG3ModMaker");
            byte[] zip;
            try { zip = await http.GetByteArrayAsync(Source); }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
            {
                throw new UserError("The sound decoder could not be downloaded. Check the internet connection and try again.");
            }
            if (zip.Length > 60_000_000) throw new UserError("The download is not what was expected, so it was not used.");
            var fresh = Dir + ".new";
            if (Directory.Exists(fresh)) Directory.Delete(fresh, true);
            Directory.CreateDirectory(fresh);
            using (var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read)) archive.ExtractToDirectory(fresh, true);
            if (!File.Exists(Path.Combine(fresh, "vgmstream-cli.exe"))) throw new UserError("The download is not what was expected, so it was not used.");
            if (Directory.Exists(Dir)) Directory.Delete(Dir, true);
            Directory.Move(fresh, Dir);
        }
        finally { One.Release(); }
    }

    /// <summary>One of the game's sound files as a WAV file the page can play. Kept, so a line is decoded once.</summary>
    public static byte[] ToWav(string name, Func<byte[]> wem)
    {
        if (!Installed) throw new UserError("The sound decoder is not there yet. Press “Get the sound decoder” first.");
        var dir = Path.Combine(SettingsStore.CacheDir, "voice");
        Directory.CreateDirectory(dir);
        var safe = new string(name.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray());
        var wav = Path.Combine(dir, safe + ".wav");
        if (File.Exists(wav)) return File.ReadAllBytes(wav);
        var source = Path.Combine(dir, safe + ".wem");
        File.WriteAllBytes(source, wem());
        try
        {
            var start = new ProcessStartInfo(Exe) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add("-o");
            start.ArgumentList.Add(wav);
            start.ArgumentList.Add(source);
            using var process = Process.Start(start)!;
            process.StandardOutput.ReadToEndAsync();
            process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(30_000))
            {
                process.Kill();
                throw new UserError("The sound decoder took too long on this line.");
            }
            if (process.ExitCode != 0 || !File.Exists(wav)) throw new UserError("The sound decoder could not read this line.");
            return File.ReadAllBytes(wav);
        }
        finally { File.Delete(source); }
    }
}

public partial class GameData
{
    private const string VoicePak = "Data/Localization/Voice.pak";
    private Dictionary<string, PakEntry>? _voiceSounds;
    private readonly Dictionary<string, Dictionary<string, string>> _voiceSources = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The game's sound file of a line of a speaker: its name and its bytes.</summary>
    public (string Name, Func<byte[]> Read) VoiceSound(string speakerId, string handle)
    {
        Dictionary<string, string>? sources;
        lock (_lock) _voiceSources.TryGetValue(speakerId, out sources);
        if (sources == null)
        {
            sources = new Dictionary<string, string>(StringComparer.Ordinal);
            if (VoiceMeta(speakerId) is { } meta)
                foreach (var region in meta.Regions.Values)
                    foreach (var line in region.Descendants("VoiceTextMetaData"))
                        if (line.Str("MapKey") is { } key && line.Kids("MapValue").FirstOrDefault()?.Str("Source") is { } file)
                            sources[key] = file;
            lock (_lock) _voiceSources[speakerId] = sources;
        }
        if (!sources.TryGetValue(handle, out var name)) throw new UserError("The game has no sound for that line.");
        lock (_lock)
        {
            if (_voiceSounds == null)
            {
                var bytes = _source.Bytes();
                if (!bytes.Exists(VoicePak)) throw new UserError("The game's voice archive was not found.");
                _voiceSounds = new Dictionary<string, PakEntry>(StringComparer.OrdinalIgnoreCase);
                foreach (var f in PakFile.Open(bytes, VoicePak).Files)
                    if (!f.IsDeletion) _voiceSounds[Path.GetFileName(f.Name)] = f;
            }
            if (!_voiceSounds.TryGetValue(name, out var entry)) throw new UserError("The game's sound file of that line was not found.");
            return (name, () => { lock (_lock) return entry.Read(); });
        }
    }
}

public partial class ModBuilder
{
    public static string VoiceSpellName(ModProject p, ModVoice v) => $"Shout_{p.Folder}_Voice_{Guid.Parse(v.Id).ToString("N")[..8]}";
    public static string VoiceRestoreSpellName(ModProject p) => $"Shout_{p.Folder}_Voice_Own";

    private static string ScriptConfig(string folder)
    {
        var table = new string(folder.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray());
        return "{\n    \"RequiredVersion\": 27,\n    \"ModTable\": \"" + table + "\",\n    \"FeatureFlags\": [\"Lua\"]\n}\n";
    }

    /// <summary>
    /// A spell per voice that switches the character who casts it to that voice, and one that gives the
    /// character's own voice back. The Script Extender does the switching and hands the spells out.
    /// </summary>
    private void WriteVoiceSpells(ModProject project, List<ModVoice> voices, Func<string[], string> outPath, List<LocalizedText> loca, List<string> warnings)
    {
        voices = voices.Where(v => v.Spell).ToList();
        if (voices.Count == 0) return;
        var f = project.Folder;
        var stats = new StringBuilder();
        void Spell(string name, string title, string description)
        {
            var nameHandle = "h" + StableGuid($"{name}|name").Replace('-', 'g');
            var descHandle = "h" + StableGuid($"{name}|description").Replace('-', 'g');
            loca.Add(new LocalizedText { Key = nameHandle, Version = 1, Text = title });
            loca.Add(new LocalizedText { Key = descHandle, Version = 1, Text = description });
            // From the stock Dash shout, so the cast has the animation and effects the game needs to play it.
            stats.AppendLine($"new entry \"{name}\"");
            stats.AppendLine("type \"SpellData\"");
            stats.AppendLine("data \"SpellType\" \"Shout\"");
            stats.AppendLine("using \"Shout_Dash\"");
            stats.AppendLine("data \"SpellProperties\" \"\"");
            stats.AppendLine("data \"TargetConditions\" \"Self()\"");
            stats.AppendLine($"data \"Icon\" \"{HelperIcon(project, name == VoiceRestoreSpellName(project) ? "voiceown" : "voice")}\"");
            stats.AppendLine($"data \"DisplayName\" \"{nameHandle};1\"");
            stats.AppendLine($"data \"Description\" \"{descHandle};1\"");
            stats.AppendLine("data \"TooltipStatusApply\" \"\"");
            stats.AppendLine("data \"AIFlags\" \"CanNotUse\"");
            stats.AppendLine("data \"UseCosts\" \"\"");
            stats.AppendLine("data \"SpellFlags\" \"IgnoreSilence\"");
            stats.AppendLine("data \"SpellActionType\" \"\"");
            stats.AppendLine("data \"SpellCategory\" \"\"");
            stats.AppendLine();
        }

        var lua = new StringBuilder();
        lua.AppendLine("-- Written by BG3 Mod Maker. Spells that switch the character who casts them to one of this mod's voices.");
        lua.AppendLine("local VOICES = {");
        foreach (var v in voices)
        {
            Spell(VoiceSpellName(project, v), $"Voice: {v.DisplayName}", $"Switches this character to the voice “{v.DisplayName}”.");
            lua.AppendLine($"    [\"{VoiceSpellName(project, v)}\"] = {{ voice = \"{v.Id}\", speaker = \"{v.SpeakerId}\" }},");
        }
        lua.AppendLine("}");
        Spell(VoiceRestoreSpellName(project), "Voice: my own again", "Gives this character the voice it had before one of this mod's voices was used.");
        lua.AppendLine($"local RESTORE = \"{VoiceRestoreSpellName(project)}\"");
        // The game's own voices, both as voice ids and as speaker ids: what a character carries now tells which of the two the game keeps.
        lua.AppendLine("local NAMES = {");
        foreach (var s in _game.Voices()) lua.AppendLine($"    [\"{s.Id}\"] = \"{s.Name.Replace("\\", "").Replace("\"", "")}\",");
        foreach (var v in voices) lua.AppendLine($"    [\"{v.Id}\"] = \"this mod's voice\",");
        lua.AppendLine("}");
        lua.AppendLine("local STOCK_SPEAKERS = {");
        foreach (var s in _game.Voices().Select(v => v.SpeakerId).Distinct()) lua.AppendLine($"    [\"{s}\"] = true,");
        lua.AppendLine("}");
        lua.Append(VoiceScript);

        WriteText(outPath(new[] { "Public", f, "Stats", "Generated", "Data", "Spell_ModVoices.txt" }), stats.ToString());
        WriteText(outPath(new[] { "Mods", f, "ScriptExtender", "Config.json" }), ScriptConfig(f));
        WriteText(outPath(new[] { "Mods", f, "ScriptExtender", "Lua", "BootstrapServer.lua" }), lua.ToString());
        warnings.Add("The voice spells need the Script Extender: it hands them to the party and switches the voice. Without it the voices are still offered in character creation.");
    }

    private const string VoiceScript = """

local logLines = {}
local function log(text)
    if #logLines >= 200 then return end
    logLines[#logLines + 1] = tostring(text)
    pcall(function() Ext.IO.SaveFile("modvoices_log.txt", table.concat(logLines, string.char(10))) end)
end

PersistentVars = PersistentVars or {}

-- what the game holds about a voice, written out for finding faults
local function report(title, get)
    local ok, text = pcall(function()
        local value = get()
        if value == nil then return "nothing" end
        local plain = value
        pcall(function() plain = Ext.Types.Serialize(value) end)
        return Ext.Json.Stringify(plain)
    end)
    log(title .. ": " .. tostring(text))
end

local function guidOf(character)
    return string.sub(tostring(character), -36)
end

local function setVoice(character, id)
    local entity = Ext.Entity.Get(guidOf(character))
    if not entity or not entity.Voice then
        log("no voice on " .. tostring(character))
        return false
    end
    entity.Voice.Voice = id
    entity:Replicate("Voice")
    return true
end

local function grant()
    local ok, err = pcall(function()
        for _, row in pairs(Osi.DB_Players:Get(nil)) do
            for spell in pairs(VOICES) do Osi.AddSpell(row[1], spell, 0, 0) end
            Osi.AddSpell(row[1], RESTORE, 0, 0)
        end
    end)
    if not ok then log("grant: " .. tostring(err)) end
end

Ext.Osiris.RegisterListener("LevelGameplayStarted", 2, "after", function() grant() end)
Ext.Osiris.RegisterListener("CharacterJoinedParty", 1, "after", function() grant() end)

Ext.Osiris.RegisterListener("UsingSpell", 5, "after", function(caster, spell)
    local ok, err = pcall(function()
        local who = guidOf(caster)
        PersistentVars.own = PersistentVars.own or {}
        if spell == RESTORE then
            local own = PersistentVars.own[who]
            if own and setVoice(caster, own) then
                PersistentVars.own[who] = nil
                log("own voice back on " .. who)
            end
            return
        end
        local to = VOICES[spell]
        if not to then return end
        local entity = Ext.Entity.Get(who)
        local now = entity and entity.Voice and tostring(entity.Voice.Voice) or nil
        if not now then
            log("no voice on " .. who)
            return
        end
        local mine = false
        for _, v in pairs(VOICES) do
            if now == v.voice or now == v.speaker then mine = true end
        end
        if not mine then PersistentVars.own[who] = PersistentVars.own[who] or now end
        -- the game keeps either the voice's id or its speaker's on a character
        local id = STOCK_SPEAKERS[PersistentVars.own[who] or now] and to.speaker or to.voice
        if setVoice(caster, id) then log(who .. ": " .. now .. " -> " .. id) end
        local own = PersistentVars.own[who]
        log("own voice: " .. tostring(own) .. " (" .. tostring(NAMES[own or ""]) .. ")")
        report("the new voice as the game knows it", function() return Ext.StaticData.Get(id, "Voice") end)
        report("the own voice as the game knows it", function() return Ext.StaticData.Get(own or now, "Voice") end)
        report("Voice", function() return entity.Voice end)
        report("VoiceTag", function() return entity.VoiceTag end)
        report("Speaker", function() return entity.Speaker end)
    end)
    if not ok then log("cast: " .. tostring(err)) end
end)
""";
}
