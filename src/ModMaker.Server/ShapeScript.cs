namespace ModMaker;

// The game drives 39 face shapes from its own animations but has nothing for blinking (its heads blink
// with eyelid bones). A mod whose models have a blink shape gets a small Script Extender script that
// blinks them. Without the Script Extender the mod still works; the eyes just stay open.

public partial class ModBuilder
{
    /// <summary>Adds the blink script when a model of the mod has the blink shape. Returns true when it was added.</summary>
    private static bool WriteShapeScript(string buildDir, string folder, List<string> warnings)
    {
        var blink = ShapeDrivers.ShapeName("blink");
        bool HasBlink(string gr2)
        {
            try
            {
                return (LSLib.Granny.GR2Utils.LoadModel(gr2).Meshes ?? new())
                    .Any(m => m.MorphTargets?.Any(t => string.Equals(t.ScalarName, blink, StringComparison.OrdinalIgnoreCase)) == true);
            }
            catch (Exception) { return false; }
        }
        if (!Directory.EnumerateFiles(buildDir, "*.gr2", SearchOption.AllDirectories).Any(HasBlink)) return false;
        var dir = Path.Combine(buildDir, "Mods", folder, "ScriptExtender");
        Directory.CreateDirectory(Path.Combine(dir, "Lua"));
        var table = new string(folder.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray());
        File.WriteAllText(Path.Combine(dir, "Config.json"),
            "{\n    \"RequiredVersion\": 27,\n    \"ModTable\": \"" + table + "\",\n    \"FeatureFlags\": [\"Lua\"]\n}\n");
        File.WriteAllText(Path.Combine(dir, "Lua", "BootstrapClient.lua"), BlinkScript);
        warnings.Add("A model of this mod has a blink shape key, so a small Script Extender script was added that blinks it in game. Players without the Script Extender can still use the mod; the eyes then do not blink.");
        return true;
    }

    private const string BlinkScript = """
-- Written by BG3 Mod Maker. Blinks the characters whose models have a blink shape key, and gives the
-- Script Extender console a few commands for trying shape keys:
--   !shapes                 list the shape keys on your character's models
--   !shape <name> <weight>  set one (0..1); the name is tried as given and in the game's spellings
--   !shapeclear             give them back to the game
--   !blink                  turn the blinking off or on

local BLINK = { "blink_bs_driver", "head_blendshape.blink_bs", "blink_bs", "blink" }
local EVERY, CLOSE, OPEN = 3.4, 0.09, 0.11   -- seconds: between blinks, closing, opening
local enabled = true
local targets = {}
local nextScan = 0
local lastWeight = -1

-- A short report of what the game makes of the shape keys, written to
-- %LOCALAPPDATA%/Larian Studios/Baldur's Gate 3/Script Extender/shapekeys_log.txt
local logLines = {}
local logged = 0
local function log(text)
    if logged >= 400 then return end
    logged = logged + 1
    logLines[#logLines + 1] = tostring(text)
    pcall(function() Ext.IO.SaveFile("shapekeys_log.txt", table.concat(logLines, string.char(10))) end)
end

local errors = 0
local function try(fn)
    local ok, result = pcall(fn)
    if ok then return result end
    if errors < 25 then
        errors = errors + 1
        log("error: " .. tostring(result))
    end
    return nil
end

local function describe(entity, label)
    local v = try(function() return entity.Visual.Visual end)
    if v == nil then log(label .. ": no visual") return end
    log(label .. ": blendshape_base bone index " .. tostring(try(function() return v.BlendShapeBase end)))
    local n, withShapes = 0, 0
    local function walk(visual, depth, path)
        if visual == nil or depth > 6 then return end
        log(string.format("%s:  part '%s': blendshape_base bone index %s", label, path, tostring(try(function() return visual.BlendShapeBase end))))
        for i, desc in ipairs(try(function() return visual.ObjectDescs end) or {}) do
            local r = desc.Renderable
            if r ~= nil then
                n = n + 1
                local bs = try(function() return r.BlendShape end)
                local drivers = bs ~= nil and try(function() return r.Model.BlendShapeModelData.Data.MorphTargetDrivers end) or nil
                if bs ~= nil then
                    withShapes = withShapes + 1
                    local names = {}
                    for _, d in ipairs(drivers or {}) do names[#names + 1] = tostring(d) end
                    local weights = try(function() return bs.Weights end) or {}
                    log(string.format("%s:   model %s.%d: weights %d, drivers %d: %s", label, path, i, #weights, #names, table.concat(names, " "):sub(1, 600)))
                    for _, name in ipairs({ "blink_bs_driver", "head_blendshape.blink_bs", "blink_bs", "blink" }) do
                        local ok, result = pcall(function() return r:SetBlendShapeWeight(name, 0) end)
                        log(string.format("%s:     SetBlendShapeWeight(%s) -> %s %s", label, name, tostring(ok), tostring(result)))
                    end
                end
            end
        end
        for i, att in ipairs(try(function() return visual.Attachments end) or {}) do
            if att.Visual ~= nil then walk(att.Visual, depth + 1, path .. "/" .. i) end
        end
    end
    walk(v, 0, "")
    log(string.format("%s: %d model(s), %d with shape keys", label, n, withShapes))
end

local function eachRenderable(visual, fn, depth)
    if visual == nil or depth > 6 then return end
    for _, desc in ipairs(try(function() return visual.ObjectDescs end) or {}) do
        local r = desc.Renderable
        if r ~= nil then fn(r) end
    end
    for _, att in ipairs(try(function() return visual.Attachments end) or {}) do
        if att.Visual ~= nil then eachRenderable(att.Visual, fn, depth + 1) end
    end
end

local function visualOf(entity)
    return try(function() return entity.Visual.Visual end)
end

local function variants(name)
    local bare = name:gsub("^head_blendshape%.", ""):gsub("_driver$", ""):gsub("_bs$", "")
    return { name, bare .. "_bs_driver", "head_blendshape." .. bare .. "_bs", bare .. "_bs", bare }
end

local function setOn(entity, names, weight)
    local hits = 0
    eachRenderable(visualOf(entity), function(r)
        local bs = try(function() return r.BlendShape end)
        if bs == nil then return end
        for _, n in ipairs(names) do
            if try(function() return r:SetBlendShapeWeight(n, weight) end) then
                hits = hits + 1
                -- also written straight into the model's weights, for models the game does not update itself
                pcall(function()
                    for i, d in ipairs(r.Model.BlendShapeModelData.Data.MorphTargetDrivers) do
                        if tostring(d) == n then bs.Weights[i] = weight end
                    end
                end)
                return
            end
        end
    end, 0)
    return hits
end

-- what the game left in the blink weight since the last write (shows whether a write sticks)
local function blinkWeights(entity)
    local out = {}
    eachRenderable(visualOf(entity), function(r)
        local bs = try(function() return r.BlendShape end)
        if bs == nil then return end
        pcall(function()
            for i, d in ipairs(r.Model.BlendShapeModelData.Data.MorphTargetDrivers) do
                local name = tostring(d)
                if name:find("blink") then out[#out + 1] = string.format("%s[%d]=%.2f", name, i, bs.Weights[i]) end
            end
        end)
    end, 0)
    return table.concat(out, " ")
end

-- true when the game's own eyelid-driven blink shape is well on its way shut
local function gameCloses(entity)
    local shut = false
    eachRenderable(visualOf(entity), function(r)
        local bs = try(function() return r.BlendShape end)
        if bs == nil or shut then return end
        pcall(function()
            for i, d in ipairs(r.Model.BlendShapeModelData.Data.MorphTargetDrivers) do
                if tostring(d) == "blink_l_bs_driver" and (bs.Weights[i] or 0) > 0.3 then shut = true end
            end
        end)
    end, 0)
    return shut
end

local scans = 0
local describedFound = 0
local compared = 0
local readbacks = 0
local function scan()
    local found = {}
    local list = try(function() return Ext.Entity.GetAllEntitiesWithComponent("ClientCharacter") end) or {}
    for _, entity in ipairs(list) do
        if setOn(entity, BLINK, 0) > 0 then found[#found + 1] = entity end
    end
    targets = found
    scans = scans + 1
    -- for comparison: a few of the game's own faces with shape keys
    if #list > 0 and compared < 4 and scans <= 40 then
        local mine = {}
        for _, e in ipairs(found) do mine[e] = true end
        for _, entity in ipairs(list) do
            if compared >= 4 then break end
            if not mine[entity] then
                local line = {}
                eachRenderable(visualOf(entity), function(r)
                    local bs = try(function() return r.BlendShape end)
                    if bs == nil then return end
                    local weights = try(function() return bs.Weights end) or {}
                    local drivers = try(function() return r.Model.BlendShapeModelData.Data.MorphTargetDrivers end) or {}
                    line[#line + 1] = string.format("weights %d / drivers %d", #weights, #drivers)
                end, 0)
                if #line > 0 then
                    compared = compared + 1
                    log("a game character with shape keys: " .. table.concat(line, "; "))
                end
            end
        end
    end
    if #found > 0 and describedFound < 2 then
        describedFound = describedFound + 1
        log(string.format("scan %d: %d character(s) in view, %d with a blink shape", scans, #list, #found))
        for i, entity in ipairs(found) do
            if i <= 2 then describe(entity, "blinking character " .. i) end
        end
    end
    if scans <= 3 or scans % 15 == 0 then
        log(string.format("scan %d: %d character(s) in view, %d with a blink shape", scans, #list, #found))
        if scans <= 3 or #found == 0 then
            local host = try(function() return _C() end)
            if host ~= nil then describe(host, "your character") else log("no character of yours yet") end
        end
    end
end

Ext.Events.Tick:Subscribe(function()
    if not enabled then return end
    local now = Ext.Utils.MonotonicTime() / 1000.0
    if now >= nextScan then
        nextScan = now + 4.0
        try(scan)
    end
    local t = now % EVERY
    local w = 0
    if t < CLOSE then w = t / CLOSE elseif t < CLOSE + OPEN then w = 1 - (t - CLOSE) / OPEN end
    if w == lastWeight then return end
    lastWeight = w
    -- while the game itself holds the eyes shut (asleep), the script adds nothing on top
    if w > 0 and #targets > 0 and gameCloses(targets[1]) then w = 0 end
    if w > 0 and readbacks < 12 and #targets > 0 then
        readbacks = readbacks + 1
        log(string.format("blink: writing %.2f; the game holds %s", w, blinkWeights(targets[1])))
    end
    for _, entity in ipairs(targets) do
        try(function() setOn(entity, BLINK, w) end)
    end
end)

Ext.RegisterConsoleCommand("blink", function()
    enabled = not enabled
    if not enabled then
        for _, entity in ipairs(targets) do try(function() setOn(entity, BLINK, 0) end) end
    end
    print("[shape keys] blinking " .. (enabled and "on" or "off") .. " (" .. #targets .. " character(s) with a blink shape)")
end)

Ext.RegisterConsoleCommand("shapes", function()
    local v = visualOf(_C())
    if v == nil then print("[shape keys] no character model found") return end
    print("[shape keys] blendshape_base bone index: " .. tostring(try(function() return v.BlendShapeBase end)))
    local n = 0
    eachRenderable(v, function(r)
        local bs = try(function() return r.BlendShape end)
        if bs == nil then return end
        n = n + 1
        local weights = try(function() return bs.Weights end) or {}
        local line = {}
        for i, w in ipairs(weights) do line[#line + 1] = string.format("%d=%.2f", i, w) end
        print(string.format("[shape keys] model %d: %d shape keys; weights %s", n, #weights, table.concat(line, " ")))
        local names = try(function() return r.Model.BlendShapeModelData.Data.MorphTargetDrivers end)
        if names ~= nil then
            local list = {}
            for _, d in ipairs(names) do list[#list + 1] = tostring(d) end
            print("[shape keys]   driven by: " .. table.concat(list, ", "))
        end
    end, 0)
    if n == 0 then print("[shape keys] none of this character's models has shape keys") end
end)

Ext.RegisterConsoleCommand("shape", function(_, name, weight)
    local w = tonumber(weight or "1") or 1
    print(string.format("[shape keys] %s = %.2f on %d model(s)", tostring(name), w, setOn(_C(), variants(name or "blink"), w)))
end)

Ext.RegisterConsoleCommand("shapeclear", function()
    local n = 0
    eachRenderable(visualOf(_C()), function(r)
        if try(function() return r.BlendShape end) ~= nil and try(function() return r:ClearBlendShapeWeights("") end) then n = n + 1 end
    end, 0)
    print("[shape keys] cleared on " .. n .. " model(s)")
end)

log("blink script loaded; Script Extender version " .. tostring(try(function() return Ext.Utils.Version() end)))
print("[shape keys] blink script loaded: !shapes, !shape <name> <weight>, !shapeclear, !blink")
""";
}
