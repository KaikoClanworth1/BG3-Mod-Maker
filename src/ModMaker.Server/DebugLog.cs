using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LSLib.LS;

namespace ModMaker;

// A log kept while the game runs, for finding out afterwards what played: the conversations and cutscenes that
// started, the animation steps of the cutscene that was running, and the spells cast. It goes into the mod with
// the debug spawn spell (so never into a published mod), as two Script Extender scripts that each keep the last
// five minutes and write them to the Script Extender's folder. A second debug spell puts a mark in the log ("it
// looked wrong just now"). The mod maker reads the two files and names what it can.

public partial class ModBuilder
{
    public static string DebugMarkSpellName(ModProject p) => $"Shout_{p.Folder}_DebugMark";

    /// <summary>Adds the two log scripts and hooks them into the mod's start-up scripts (which may already be there).</summary>
    private static void WriteDebugLog(string buildDir, ModProject project)
    {
        var dir = Path.Combine(buildDir, "Mods", project.Folder, "ScriptExtender");
        var lua = Path.Combine(dir, "Lua");
        Directory.CreateDirectory(lua);
        File.WriteAllText(Path.Combine(dir, "Config.json"), ScriptConfig(project.Folder));
        File.WriteAllText(Path.Combine(lua, "ModMakerLogClient.lua"), LogClientScript);
        File.WriteAllText(Path.Combine(lua, "ModMakerLogServer.lua"), LogServerScript.Replace("@MARK@", DebugMarkSpellName(project)));
        foreach (var (file, wanted) in new[] { ("BootstrapClient.lua", "ModMakerLogClient.lua"), ("BootstrapServer.lua", "ModMakerLogServer.lua") })
        {
            var path = Path.Combine(lua, file);
            var line = $"Ext.Require(\"{wanted}\")";
            var text = File.Exists(path) ? File.ReadAllText(path) : "-- Written by BG3 Mod Maker.\n";
            if (!text.Contains(line)) File.WriteAllText(path, text.TrimEnd() + "\n\n" + line + "\n");
        }
    }

    private const string LogCommon = """
local KEEP = 5 * 60 * 1000   -- milliseconds kept
local events = {}
local dirty = false
local function now() return Ext.Utils.MonotonicTime() end
local function push(kind, data)
    local t = now()
    events[#events + 1] = { t = t, kind = kind, data = data }
    while #events > 0 and (t - events[1].t > KEEP or #events > 1500) do table.remove(events, 1) end
    dirty = true
end
local function save(force)
    if not dirty and not force then return end
    dirty = false
    pcall(function() Ext.IO.SaveFile(FILE, Ext.Json.Stringify({ saved = now(), events = events })) end)
end
""";

    private const string LogClientScript = """
-- Written by BG3 Mod Maker (debug). Notes which animation steps the running cutscene plays.
local FILE = "modmaker_log_client.json"
""" + LogCommon + """

-- what a cutscene step holds, as text short enough to keep
local function describe(component)
    local ok, text = pcall(function() return Ext.Json.Stringify(Ext.Types.Serialize(component), { Beautify = false }) end)
    if not ok or type(text) ~= "string" then return nil end
    if #text > 1800 then text = string.sub(text, 1, 1800) end
    return text
end

local seen = {}       -- the steps that were there at the last look
local sinceLook, sinceSave = 0, 0
local cost, looks, off = 0, 0, false

local function look()
    local started = now()
    local here = {}
    for _, name in ipairs({ "TLAnimation", "TLLayeredAnimation", "TLAdditiveAnimation" }) do
        local ok, list = pcall(function() return Ext.Entity.GetAllEntitiesWithComponent(name) end)
        if ok and list then
            for _, entity in ipairs(list) do
                local text = describe(entity[name])
                if text then
                    here[text] = true
                    if not seen[text] then push("step", { kind = name, text = text }) end
                end
            end
        end
    end
    seen = here
    -- never a burden on the game: if looking takes long, it stops
    cost = cost + (now() - started)
    looks = looks + 1
    if looks >= 40 then
        if cost / looks > 6 then
            off = true
            push("note", { text = "the animation log switched itself off: looking took " .. tostring(cost / looks) .. " ms each time" })
        end
        cost, looks = 0, 0
    end
end

-- Which part of your character is out of shape. Twice a second every model your character is drawn with is
-- looked at: how big the game takes it to be, and how far its shape keys are pushed. A part that is suddenly
-- metres wide (a screen full of one colour) or a shape key pushed far past its end is written down with its name.
local sinceWatch, sinceBeat, sinceOdd = 0, 55, 10
local boundField = nil
local function sizeOf(o)
    for _, name in ipairs(boundField and { boundField } or { "WorldBound", "WorldBounds", "BaseBound", "Bound" }) do
        local ok, size = pcall(function()
            local b = o[name]
            return { b.Max[1] - b.Min[1], b.Max[2] - b.Min[2], b.Max[3] - b.Min[3] }
        end)
        if ok and size and size[1] then boundField = name; return size end
    end
    return nil
end
local function nameOf(visual)
    for _, field in ipairs({ "Name", "Template", "SourceFile" }) do
        local ok, text = pcall(function() return visual.VisualResource[field] end)
        if ok and type(text) == "string" and #text > 0 then return string.sub(text, -90) end
    end
    return "?"
end
local function watch()
    local ok, visual = pcall(function() return _C().Visual.Visual end)
    if not ok or visual == nil then return end
    local parts, odd = 0, {}
    local function walk(v, depth)
        if v == nil or depth > 6 then return end
        local name = nameOf(v)
        local okd, descs = pcall(function() return v.ObjectDescs end)
        for i, desc in ipairs(okd and descs or {}) do
            local r = desc.Renderable
            if r ~= nil then
                parts = parts + 1
                local size = sizeOf(r)
                local big = 0
                for _, s in ipairs(size or {}) do
                    if s ~= s or s > 1e6 then big = 1e6 elseif s > big then big = s end
                end
                local push_, weight = false, 0
                pcall(function()
                    for _, w in ipairs(r.BlendShape.Weights) do
                        if w ~= w then weight = 1e6 elseif math.abs(w) > weight then weight = math.abs(w) end
                    end
                end)
                if big > 6 or weight > 2 then
                    odd[#odd + 1] = { part = name, model = i, size = big, weight = weight }
                end
            end
        end
        local oka, atts = pcall(function() return v.Attachments end)
        for _, att in ipairs(oka and atts or {}) do
            if att.Visual ~= nil then walk(att.Visual, depth + 1) end
        end
    end
    walk(visual, 0)
    if #odd > 0 and sinceOdd >= 2 then
        sinceOdd = 0
        while #odd > 8 do table.remove(odd) end
        push("shape", { parts = odd })
        save(true)
    end
    if sinceBeat >= 60 then
        sinceBeat = 0
        push("watch", { parts = parts, sizes = boundField or "none" })
    end
end

Ext.Events.Tick:Subscribe(function(e)
    local dt = (e.Time and e.Time.DeltaTime) or 0.016
    sinceLook = sinceLook + dt
    sinceSave = sinceSave + dt
    sinceWatch = sinceWatch + dt
    sinceBeat = sinceBeat + dt
    sinceOdd = sinceOdd + dt
    if sinceWatch >= 0.5 then
        sinceWatch = 0
        pcall(watch)
    end
    if not off and sinceLook >= 0.3 then
        sinceLook = 0
        pcall(look)
    end
    if sinceSave >= 4 then
        sinceSave = 0
        save(false)
    end
end)
""";

    private const string LogServerScript = """
-- Written by BG3 Mod Maker (debug). Notes the conversations and cutscenes that start and the spells cast.
local FILE = "modmaker_log_server.json"
local MARK = "@MARK@"
""" + LogCommon + """

local function listen(name, arity, kind, pick)
    pcall(function()
        Ext.Osiris.RegisterListener(name, arity, "after", function(...)
            local ok, data = pcall(pick, ...)
            push(kind, ok and data or {})
            save(true)
        end)
    end)
end

listen("DialogStarted", 2, "dialog", function(dialog) return { name = tostring(dialog) } end)
listen("AutomatedDialogStarted", 2, "dialog", function(dialog) return { name = tostring(dialog), automated = true } end)
listen("DialogEnded", 2, "dialog-end", function(dialog) return { name = tostring(dialog) } end)
listen("UsingSpell", 5, "spell", function(caster, spell)
    if spell == MARK then return { name = "MARK", mark = true } end
    return { name = tostring(spell), caster = string.sub(tostring(caster), -36) }
end)
listen("LevelGameplayStarted", 2, "level", function(level) return { name = tostring(level) } end)

-- what everybody in a conversation has in the hands, so the mod maker can show the same things
local SLOTS = { "Melee Main Weapon", "Melee Offhand Weapon", "Ranged Main Weapon", "Ranged Offhand Weapon" }
local function gear(character, who)
    if not character or character == "" then return end
    for _, slot in ipairs(SLOTS) do
        local ok, item = pcall(Osi.GetEquippedItem, character, slot)
        if ok and item and item ~= "" then
            local ok2, template = pcall(Osi.GetTemplate, item)
            if ok2 and template then push("gear", { who = who, character = tostring(character), slot = slot, template = tostring(template) }) end
        end
    end
end
pcall(function()
    Ext.Osiris.RegisterListener("DialogStarted", 2, "after", function(dialog, instance)
        local found = 0
        for i = 1, 4 do
            local ok, c = pcall(Osi.DialogGetInvolvedPlayer, instance, i)
            if ok and c and c ~= "" then found = found + 1; pcall(gear, c, "player") end
        end
        for i = 1, 6 do
            local ok, c = pcall(Osi.DialogGetInvolvedNPC, instance, i)
            if ok and c and c ~= "" then pcall(gear, c, "other") end
        end
        if found == 0 then pcall(function() gear(Osi.GetHostCharacter(), "player") end) end
        save(true)
    end)
end)
""";
}

public record DebugLogEntry(double SecondsAgo, string Kind, string Text, List<DebugLogClip> Clips, bool Mark = false, List<DebugLogItem>? Items = null);
/// <summary>Something a character of a logged conversation had in the hands: whose, which hand, and its model.</summary>
public record DebugLogItem(string Who, string Whose, string Slot, string Name, string? Model);
public record DebugLogClip(string Id, string Label);

public partial class GameData
{
    private static readonly Regex GuidInText = new("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");

    private static string ScriptExtenderDir => Path.Combine(SettingsStore.UserDataDir, "Script Extender");

    /// <summary>
    /// What the game logged in the last minutes, newest first, with the animations of the previewed body that each
    /// entry names: for a conversation or cutscene, the clips the player plays in it; for a cutscene step, the
    /// clip it plays.
    /// </summary>
    public List<DebugLogEntry> DebugLog(string bodyKey)
    {
        var result = new List<DebugLogEntry>();
        var raw = new List<(double T, string Kind, JsonElement Data)>();
        double latest = 0;
        foreach (var file in new[] { "modmaker_log_server.json", "modmaker_log_client.json" })
        {
            var path = Path.Combine(ScriptExtenderDir, file);
            if (!File.Exists(path)) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.TryGetProperty("saved", out var saved)) latest = Math.Max(latest, saved.GetDouble());
                if (!doc.RootElement.TryGetProperty("events", out var events) || events.ValueKind != JsonValueKind.Array) continue;
                foreach (var e in events.EnumerateArray())
                    raw.Add((e.GetProperty("t").GetDouble(), e.GetProperty("kind").GetString() ?? "", e.TryGetProperty("data", out var d) ? d.Clone() : default));
            }
            catch (Exception e) { Console.Error.WriteLine($"The game's log {file} could not be read: {e.Message}"); }
        }
        if (raw.Count == 0) return result;
        latest = Math.Max(latest, raw.Max(r => r.T));

        // this body's animations by what a timeline can name them with: a slot, or the clip's own entry
        var animations = BodyAnimations(bodyKey);
        var prefix = GetBody(bodyKey).AssetPrefix!;
        var byLabel = animations.GroupBy(a => a.Label, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var bySlot = new Dictionary<string, BodyAnimation>(StringComparer.OrdinalIgnoreCase);
        lock (_lock)
        {
            if (_bodySlots.TryGetValue(prefix + (WithRomance ? "|romance" : ""), out var slots))
                foreach (var (label, keys) in slots)
                    if (byLabel.TryGetValue(label, out var a))
                        foreach (var key in keys) bySlot.TryAdd(key, a);
        }
        BodyAnimation? Named(string id)
        {
            if (bySlot.TryGetValue(id, out var a)) return a;
            if (_animationFiles != null && _animationFiles.TryGetValue(id, out var file))
            {
                var name = Path.GetFileNameWithoutExtension(file);
                var at = name.IndexOf("_Rig_", StringComparison.OrdinalIgnoreCase);
                if (at >= 0 && byLabel.TryGetValue(name[(at + 5)..], out var b)) return b;
            }
            return null;
        }
        List<DebugLogClip> ClipsOf(string text) => GuidInText.Matches(text).Select(m => Named(m.Value)).Where(a => a != null)
            .DistinctBy(a => a!.Id).Select(a => new DebugLogClip(a!.Id, a.Label)).ToList();

        // what was in the hands when a conversation started (logged right after it)
        List<DebugLogItem> HandsAt(double time)
        {
            var list = new List<DebugLogItem>();
            foreach (var (t, kind, data) in raw)
            {
                if (kind != "gear" || Math.Abs(t - time) > 1500 || data.ValueKind != JsonValueKind.Object) continue;
                string Of(string name) => data.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                var template = Of("template");
                var id = template.Length >= 36 ? template[^36..] : template;
                var name = "";
                if (TemplateValue(id, "DisplayName") is { } handle) Loca.TryGetValue(handle.Split(';')[0], out name!);
                if (string.IsNullOrWhiteSpace(name)) name = (template.Length > 37 ? template[..^37] : template).Replace('_', ' ');
                var whose = Regex.Replace(Of("character"), "_[0-9a-fA-F]{8}-[0-9a-fA-F-]{27}$", "");
                whose = Regex.Replace(whose, "^(S_)?(Player_|GLO_|[A-Z]{3}_)+", "").Replace('_', ' ');
                var slot = Of("slot");
                if (list.Any(x => x.Whose == whose && x.Slot == slot)) continue;
                list.Add(new DebugLogItem(Of("who"), whose, slot, name, ItemModel(TemplateValue(id, "VisualTemplate"), name)));
            }
            return list;
        }

        var index = _cutscenes;
        foreach (var (t, kind, data) in raw.OrderByDescending(r => r.T))
        {
            var ago = Math.Round((latest - t) / 1000.0, 1);
            string Text(string name) => data.ValueKind == JsonValueKind.Object && data.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            switch (kind)
            {
                case "dialog":
                {
                    // the game names a conversation as its file, with an id at the end
                    var name = Regex.Replace(Text("name"), "_[0-9a-fA-F]{8}-[0-9a-fA-F-]{27}$", "");
                    var clips = new List<DebugLogClip>();
                    var timeline = index?.Timelines.FirstOrDefault(p => Path.GetFileNameWithoutExtension(p).Equals(name, StringComparison.OrdinalIgnoreCase));
                    if (timeline != null && !Hidden(timeline))
                    {
                        try
                        {
                            Resource content;
                            lock (_lock) content = Files.LoadResource(timeline);
                            var players = content.Regions.Values.SelectMany(r => r.Descendants("TimelineActorData")).SelectMany(d => d.Kids("Object"))
                                .Where(o => o.Kids("Value").FirstOrDefault()?.Str("IsPlayer") == "True").Select(o => o.Str("MapKey")).ToHashSet(StringComparer.OrdinalIgnoreCase);
                            foreach (var c in content.Regions.Values.SelectMany(r => r.Descendants("EffectComponent")))
                            {
                                if (c.Str("Type") != "TLAnimation" || c.Str("AnimationSourceId") is not { } slot) continue;
                                if (!players.Contains(c.Kids("Actor").FirstOrDefault()?.Str("UUID") ?? "")) continue;
                                if (Named(slot) is { } a && clips.All(x => x.Id != a.Id)) clips.Add(new DebugLogClip(a.Id, a.Label));
                            }
                        }
                        catch (Exception e) { Console.Error.WriteLine($"The cutscene {name} could not be read: {e.Message}"); }
                    }
                    result.Add(new DebugLogEntry(ago, "dialog", name, clips, Items: HandsAt(t)));
                    break;
                }
                case "step":
                {
                    var clips = ClipsOf(Text("text"));
                    if (clips.Count > 0) result.Add(new DebugLogEntry(ago, "step", clips[0].Label, clips));
                    break;
                }
                case "spell":
                    result.Add(new DebugLogEntry(ago, Text("name") == "MARK" ? "mark" : "spell", Text("name") == "MARK" ? "Marked here" : Text("name"), new(), Text("name") == "MARK"));
                    break;
                case "level":
                    result.Add(new DebugLogEntry(ago, "level", Text("name"), new()));
                    break;
                case "note":
                    result.Add(new DebugLogEntry(ago, "note", Text("text"), new()));
                    break;
                case "shape":
                {
                    // a part of the character the game drew far too big, or a shape key pushed far past its end
                    var parts = new List<string>();
                    if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("parts", out var list) && list.ValueKind == JsonValueKind.Array)
                        foreach (var p in list.EnumerateArray())
                        {
                            var name = p.TryGetProperty("part", out var n) ? n.GetString() ?? "?" : "?";
                            name = Path.GetFileNameWithoutExtension(name.Split('/').Last().Replace(".Dummy_Root.0", ""));
                            var size = p.TryGetProperty("size", out var s) && s.TryGetDouble(out var sv) ? sv : 0;
                            var weight = p.TryGetProperty("weight", out var w) && w.TryGetDouble(out var wv) ? wv : 0;
                            parts.Add(name + (size > 6 ? size >= 1e6 ? " (size not a number)" : $" ({size:0} m wide)" : "") + (weight > 2 ? weight >= 1e6 ? " (shape key not a number)" : $" (shape key at {weight:0.0})" : ""));
                        }
                    if (parts.Count > 0) result.Add(new DebugLogEntry(ago, "note", "Out of shape: " + string.Join(", ", parts.Distinct()), new(), true));
                    break;
                }
                case "watch":
                    // only the newest: shows that the watch runs and whether sizes can be read
                    if (!result.Any(r => r.Text.StartsWith("Shape watch")))
                        result.Add(new DebugLogEntry(ago, "note", $"Shape watch running: {(data.TryGetProperty("parts", out var count) ? count.ToString() : "?")} parts of your character, sizes {(Text("sizes") is "none" or "" ? "could not be read" : "read")}", new()));
                    break;
            }
        }
        return result;
    }
}
