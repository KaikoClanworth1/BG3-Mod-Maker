using System.Diagnostics;
using Microsoft.AspNetCore.Diagnostics;
using ModMaker;

// BG3MM_PORT runs a second copy next to the usual one (for testing).
var Port = int.TryParse(Environment.GetEnvironmentVariable("BG3MM_PORT"), out var customPort) ? customPort : 5088;
var baseUrl = $"http://127.0.0.1:{Port}";

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls(baseUrl); // loopback only: this is a single-user desktop tool
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.PropertyNamingPolicy = Json.Options.PropertyNamingPolicy;
    o.SerializerOptions.DefaultIgnoreCondition = Json.Options.DefaultIgnoreCondition;
    foreach (var c in Json.Options.Converters) o.SerializerOptions.Converters.Add(c);
});
builder.Services.AddSingleton<SettingsStore>();
builder.Services.AddSingleton<ProjectStore>();
builder.Services.AddSingleton<EventHub>();
builder.Services.AddSingleton<GameSource>();
builder.Services.AddSingleton<GameData>();
builder.Services.AddSingleton<ModBuilder>();
builder.Services.AddSingleton<GameLauncher>();
builder.Services.AddSingleton<InstalledMods>();
builder.Services.AddSingleton<BlenderBridge>();
builder.Services.AddSingleton<LiveFitting>();

var app = builder.Build();
app.Services.GetRequiredService<BlenderBridge>(); // registers the project upgrade hook before any request
app.Services.GetRequiredService<LiveFitting>(); // listens for fits that come back from Blender

// Every failure reaches the UI as { error } so it can be shown next to the action that caused it.
app.UseExceptionHandler(handler => handler.Run(async ctx =>
{
    var ex = ctx.Features.Get<IExceptionHandlerFeature>()?.Error;
    ctx.Response.StatusCode = ex is UserError ? 400 : 500;
    if (ex is not UserError) Console.Error.WriteLine(ex);
    await ctx.Response.WriteAsJsonAsync(new { error = ex?.Message ?? "Unknown error" });
}));

// Reached through the Project Index portal, a request carries X-Portal-User (the portal strips any
// a client sends itself); a request made on this PC carries none. The tool runs programs and changes
// game files on the computer it runs on and has no accounts of its own, so through the portal only
// its administrators get in, whatever the app's grants say. The portal's health check may ask for the status.
app.Use(async (ctx, next) =>
{
    var user = ctx.Request.Headers["X-Portal-User"].ToString();
    if (user.Length > 0)
    {
        var probe = user == "__probe" && HttpMethods.IsGet(ctx.Request.Method) && ctx.Request.Path.StartsWithSegments("/api/status");
        if (!probe && ctx.Request.Headers["X-Portal-Role"].ToString() != "admin")
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            await ctx.Response.WriteAsJsonAsync(new
            {
                error = "BG3 Mod Maker is open to the portal's administrators only: it runs programs and changes game files on the computer it runs on."
            });
            return;
        }
    }
    await next();
});

// How long the browser may keep what it has fetched. Without this every visit fetched every model and
// texture again (tens of megabytes, slow through the portal).
//  - files with a version in the address (?t=...) and the page's own hashed scripts never change: keep them;
//  - other files (the cache of game models, icons): ask whether it changed, which costs a few bytes when not.
app.Use(async (ctx, next) =>
{
    var path = ctx.Request.Path.Value ?? "";
    var file = path.StartsWith("/api/cache/", StringComparison.OrdinalIgnoreCase) ||
               (path.StartsWith("/api/projects/", StringComparison.OrdinalIgnoreCase) && path.Contains("/files/", StringComparison.OrdinalIgnoreCase));
    var script = path.StartsWith("/assets/", StringComparison.OrdinalIgnoreCase);
    if ((file || script) && HttpMethods.IsGet(ctx.Request.Method))
    {
        var versioned = script || ctx.Request.Query.ContainsKey("t");
        ctx.Response.OnStarting(() =>
        {
            if (ctx.Response.StatusCode is 200 or 206 or 304)
                ctx.Response.Headers.CacheControl = versioned ? "private, max-age=31536000, immutable" : "private, no-cache";
            return Task.CompletedTask;
        });
    }
    await next();
});

// When nothing has been asked for a while, memory that big jobs left behind (reading the game's files, converting
// models) is handed back to Windows. The tool often sits open beside the running game.
var lastRequest = Environment.TickCount64;
var tidied = true;
app.Use(async (ctx, next) =>
{
    lastRequest = Environment.TickCount64;
    tidied = false;
    await next();
});
var tidy = new System.Threading.Timer(_ =>
{
    if (tidied || Environment.TickCount64 - lastRequest < 45_000) return;
    tidied = true;
    try
    {
        if (GC.GetTotalMemory(false) < 300L * 1024 * 1024) return;
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }
    catch (Exception e) { Console.Error.WriteLine($"Tidying memory failed: {e.Message}"); }
}, null, 30_000, 15_000);

app.UseDefaultFiles();
app.UseStaticFiles();

var api = app.MapGroup("/api");

// ---- status & settings

object Status(SettingsStore s)
{
    var c = s.Current;
    var source = app.Services.GetRequiredService<GameSource>();
    return new
    {
        gamePath = c.GamePath,
        gameOk = source.Ok,
        // "browser": the game is read from the computer of whoever has the page open, through the page
        gameSource = source.Mode,
        gameSourceSetting = c.GameSource,
        gameConnected = source.IsBrowser && source.Remote.Connected,
        gameFetched = source.Remote.ReceivedBytes,
        gameWaiting = source.Remote.WaitingBytes,
        blenderPath = c.BlenderPath,
        blenderOk = File.Exists(c.BlenderPath),
        projectsDir = c.ProjectsDir,
        scriptExtender = source.ScriptExtender,
        modsDir = GameLauncher.ModsDir,
        machine = Machine.Name,
        // the library that opens the game's model files; fetched by the installer, or from the app when missing
        modelReader = ModelReader.Installed,
        version = "1.0.0"
    };
}

// What this computer has: the copies of the game and of Blender found on it, and the game's mods folder.
api.MapGet("/setup/detect", () =>
{
    var mods = 0;
    try { if (Directory.Exists(GameLauncher.ModsDir)) mods = Directory.GetFiles(GameLauncher.ModsDir, "*.pak").Length; } catch { }
    return new
    {
        machine = Machine.Name,
        games = Machine.FindGames(),
        blenders = Machine.FindBlenders(),
        modsDir = GameLauncher.ModsDir,
        modsDirExists = Directory.Exists(GameLauncher.ModsDir),
        installedMods = mods
    };
});

// The page's folder picker: it looks around the computer the app runs on (the page may be open elsewhere).
api.MapGet("/setup/browse", (string? path, string? ext) => Machine.Browse(path, ext));

api.MapGet("/status", (SettingsStore s) => Status(s));

api.MapPut("/settings", (AppSettings incoming, SettingsStore s, GameData game) =>
{
    var gameSource = incoming.GameSource is "local" or "browser" or "auto" ? incoming.GameSource.Replace("auto", "") : s.Current.GameSource;
    var gameChanged = !string.Equals(incoming.GamePath, s.Current.GamePath, StringComparison.OrdinalIgnoreCase) || gameSource != s.Current.GameSource;
    s.Save(new AppSettings
    {
        GameSource = gameSource,
        // the folder itself, or something close to it (its bin folder, the exe, the folder above)
        GamePath = Machine.NormalizeGamePath(incoming.GamePath) ?? incoming.GamePath.Trim().Trim('"'),
        BlenderPath = incoming.BlenderPath.Trim().Trim('"'),
        ProjectsDir = string.IsNullOrWhiteSpace(incoming.ProjectsDir) ? s.Current.ProjectsDir : incoming.ProjectsDir.Trim().Trim('"')
    });
    if (gameChanged) game.Reset();
    return Status(s);
});

// ---- the game on the user's own computer, read through the page
//  connect: the page lists the files of the game folder the user picked;
//  next:    the page asks which pieces are wanted (answers at once when there are any, else after 20 s);
//  data:    the page sends a piece, read from the user's disk.
api.MapPost("/gamesource/connect", (List<RemoteFileInfo> files, GameSource source, GameData game, SettingsStore s) =>
{
    if (source.Remote.Connect(files)) game.Reset();
    return Status(s);
});

api.MapGet("/gamesource/next", async (GameSource source, HttpContext ctx) => new
{
    requests = await source.Remote.Next(ctx.RequestAborted),
    known = source.Remote.Known,
    fetched = source.Remote.ReceivedBytes,
    waiting = source.Remote.WaitingBytes
});

api.MapPost("/gamesource/data/{id}", async (string id, HttpRequest request, GameSource source) =>
{
    using var ms = new MemoryStream();
    await request.Body.CopyToAsync(ms);
    source.Remote.Deliver(id, ms.ToArray());
    return Results.NoContent();
});

api.MapPost("/gamesource/fail/{id}", (string id, string? why, GameSource source) =>
{
    source.Remote.Fail(id, why ?? "unknown reason");
    return Results.NoContent();
});

api.MapGet("/events", (HttpContext ctx, EventHub hub) => hub.Stream(ctx));

// ---- projects

ModProject RequireProject(ProjectStore store, string id) =>
    store.Get(id) ?? throw new UserError("That mod project no longer exists.");

ModItem RequireItem(ModProject p, string itemId) =>
    p.Items.FirstOrDefault(i => i.Id == itemId) ?? throw new UserError("That item no longer exists.");

api.MapGet("/projects", (ProjectStore store) => store.List());
api.MapGet("/projects/{id}", (string id, ProjectStore store) => RequireProject(store, id));

api.MapPost("/projects", (ProjectInput input, ProjectStore store) =>
{
    if (string.IsNullOrWhiteSpace(input.Name)) throw new UserError("Give the mod a name.");
    return store.Create(input.Name, input.Author ?? "", input.Description ?? "");
});

api.MapPut("/projects/{id}", (string id, ProjectInput input, ProjectStore store) =>
{
    var p = RequireProject(store, id);
    if (string.IsNullOrWhiteSpace(input.Name)) throw new UserError("Give the mod a name.");
    p.Name = input.Name.Trim();
    p.Author = (input.Author ?? "").Trim();
    p.Description = (input.Description ?? "").Trim();
    store.Save(p);
    return p;
});

api.MapDelete("/projects/{id}", (string id, ProjectStore store) =>
{
    store.Delete(RequireProject(store, id));
    return Results.NoContent();
});

api.MapPost("/projects/{id}/open-folder", (string id, ProjectStore store) =>
{
    Shell.OpenFolder(store.ProjectDir(RequireProject(store, id)));
    return Results.NoContent();
});

// ---- mods already installed in the game: unpack, read decoded, edit, pack again
api.MapGet("/installed", (InstalledMods mods) => mods.List());
api.MapPost("/installed/{pak}/unpack", (string pak, bool? startOver, InstalledMods mods) => mods.Unpack(pak, startOver ?? false));
api.MapGet("/installed/{pak}/files", (string pak, InstalledMods mods) => mods.Files(pak));
api.MapGet("/installed/{pak}/file", (string pak, string path, InstalledMods mods) => mods.Read(pak, path));
api.MapPut("/installed/{pak}/file", (string pak, string path, FileText body, InstalledMods mods) => mods.Write(pak, path, body.Text));
api.MapPost("/installed/{pak}/revert", (string pak, string path, InstalledMods mods) => mods.Revert(pak, path));
api.MapGet("/installed/{pak}/image", (string pak, string path, InstalledMods mods) => Results.File(mods.Image(pak, path), "image/png"));
api.MapGet("/installed/{pak}/contents", (string pak, InstalledMods mods) => mods.Contents(pak));
api.MapGet("/installed/{pak}/entry", (string pak, string id, InstalledMods mods) => mods.Entry(pak, id));
api.MapPut("/installed/{pak}/entry", (string pak, string id, ContentChange change, InstalledMods mods) => mods.SaveEntry(pak, id, change));
api.MapPost("/installed/{pak}/entry/duplicate", (string pak, string id, string? name, InstalledMods mods) => mods.Duplicate(pak, id, name));
api.MapGet("/installed/{pak}/preview", (string pak, string? id, string? path, InstalledMods mods) => mods.EntryPreview(pak, id, path));
api.MapPost("/installed/{pak}/adopt", (string pak, InstalledMods mods) => mods.Adopt(pak));
api.MapPost("/installed/{pak}/pack", (string pak, bool? install, InstalledMods mods) => mods.Pack(pak, install ?? false));
api.MapPost("/installed/{pak}/restore", (string pak, InstalledMods mods) => mods.Restore(pak));
api.MapPost("/installed/{pak}/open-folder", (string pak, InstalledMods mods) =>
{
    Shell.OpenFolder(mods.WorkDir(pak));
    return Results.NoContent();
});
api.MapDelete("/installed/{pak}", (string pak, InstalledMods mods) =>
{
    mods.Discard(pak);
    return Results.NoContent();
});

api.MapPost("/open-mods-folder", () =>
{
    Directory.CreateDirectory(GameLauncher.ModsDir);
    Shell.OpenFolder(GameLauncher.ModsDir);
    return Results.NoContent();
});

// ---- items

api.MapPost("/projects/{id}/items", (string id, ItemInput input, ProjectStore store) =>
{
    var p = RequireProject(store, id);
    var item = new ModItem { Kind = input.Kind, DisplayName = $"New {input.Kind}" };
    item.StatName = ProjectStore.MakeStatName(p, item);
    p.Items.Add(item);
    store.Save(p);
    return p;
});

api.MapPut("/projects/{id}/items/{itemId}", (string id, string itemId, ModItem incoming, ProjectStore store, BlenderBridge bridge) =>
{
    var p = RequireProject(store, id);
    var item = RequireItem(p, itemId);
    // Only user-editable fields are taken from the client; ids, handles and mesh state stay server-owned.
    item.DisplayName = string.IsNullOrWhiteSpace(incoming.DisplayName) ? item.DisplayName : incoming.DisplayName.Trim();
    item.Description = incoming.Description ?? "";
    item.Rarity = incoming.Rarity;
    item.Price = incoming.Price is > 0 ? Math.Min(incoming.Price.Value, 1_000_000) : null;
    item.KeepHair = incoming.KeepHair;
    if (incoming.HairRaces != null) item.HairRaces = incoming.HairRaces.Distinct().ToList();
    item.HairTemplate = incoming.HairTemplate;
    if (incoming.IconMode is "default" or "stock" or "custom" &&
        (incoming.IconMode != item.IconMode || incoming.StockIcon != item.StockIcon))
    {
        item.IconMode = incoming.IconMode;
        item.StockIcon = incoming.IconMode == "stock" ? incoming.StockIcon : item.StockIcon;
        item.IconVersion = DateTime.UtcNow.Ticks;
    }
    // Fitting for one of this mod's own races, and giving an in-game item a mesh for it.
    item.ForRaceId = incoming.ForRaceId != null && p.Races.Any(r => r.Id == incoming.ForRaceId) ? incoming.ForRaceId : null;
    item.StockItem = incoming.StockItem is { TemplateId.Length: > 0 } ? incoming.StockItem : null;
    item.SeedBody = item.StockItem != null && !string.IsNullOrEmpty(incoming.SeedBody) ? incoming.SeedBody : null;
    item.HiddenAreas = incoming.HiddenAreas?.Where(a => !string.IsNullOrWhiteSpace(a)).Distinct().ToList();
    if (item.StockItem != null)
    {
        item.DisplayName = string.IsNullOrWhiteSpace(item.StockItem.Name) ? item.StockItem.Stat : item.StockItem.Name;
        // It is already in the game: the only spawn that makes sense is the debug hand-over.
        incoming.Spawn = new SpawnOptions { TutorialChest = false, DebugSpell = incoming.Spawn?.DebugSpell ?? true };
    }
    if (item.Kind == ItemKind.Body)
    {
        var eyeMovement = incoming.EyeMovement is int e && e < 100 ? Math.Clamp(e, 0, 100) : (int?)null;
        static int? Percent(int? v) => v is int x && x != 100 ? Math.Clamp(x, 0, 200) : null;
        var headChanged = item.FaceRigHead != incoming.FaceRigHead || item.EyeMovement != eyeMovement
                          || item.EvenExpressions != incoming.EvenExpressions || item.EyelidBones != incoming.EyelidBones || item.EyeExpression != Percent(incoming.EyeExpression)
                          || item.BrowExpression != Percent(incoming.BrowExpression) || item.MouthExpression != Percent(incoming.MouthExpression);
        item.FaceRigHead = incoming.FaceRigHead;
        item.EyeMovement = eyeMovement;
        item.EvenExpressions = incoming.EvenExpressions;
        item.EyelidBones = incoming.EyelidBones;
        item.EyeExpression = Percent(incoming.EyeExpression);
        item.BrowExpression = Percent(incoming.BrowExpression);
        item.MouthExpression = Percent(incoming.MouthExpression);
        item.HairPhysics = incoming.HairPhysics;
        // the head part is made from files already converted, so the setting takes effect at once
        if (headChanged) bridge.RebuildHeadParts(p, item);
    }
    if (item.Kind != ItemKind.Body)
    {
        // A race body's base is chosen by the converter in Blender, not by the client.
        item.FitBody = incoming.FitBody;
        item.Bodies = incoming.Bodies.Distinct().ToList();
        if (item.FitBody != null && !item.Bodies.Contains(item.FitBody)) item.Bodies.Add(item.FitBody);
    }
    item.Spawn = incoming.Spawn ?? new SpawnOptions();
    // how the item's physics meshes move: plain numbers, kept within what the game's clothes use
    item.Physics = incoming.Physics?.Where(p => ModelConverter.IsPhysicsMesh(p.Key) && p.Value != null).ToDictionary(p => p.Key, p => new PhysicsSetting
    {
        PullBack = p.Value.PullBack is float pull ? Math.Clamp(pull, 0f, 1000f) : null,
        Settle = p.Value.Settle is float settle ? Math.Clamp(settle, 0f, 500f) : null,
        Stiffness = p.Value.Stiffness is int stiff ? Math.Clamp(stiff, 5, 200) : null,
        Bend = p.Value.Bend is int bend ? Math.Clamp(bend, 0, 100) : null,
        Stretch = p.Value.Stretch is float stretch ? Math.Clamp(stretch, 1f, 2f) : null,
        Wind = p.Value.Wind
    });
    if (item.Physics is { Count: 0 }) item.Physics = null;
    item.PrivateSwing = incoming.PrivateSwing == null ? null : new SwingSetting
    {
        Amount = incoming.PrivateSwing.Amount is int amount ? Math.Clamp(amount, 0, 100) : null,
        Range = incoming.PrivateSwing.Range is int range ? Math.Clamp(range, 10, 400) : null,
        Stiffness = incoming.PrivateSwing.Stiffness is int swingStiff ? Math.Clamp(swingStiff, 10, 10000) : null,
        Damping = incoming.PrivateSwing.Damping is int swingDamp ? Math.Clamp(swingDamp, 10, 10000) : null
    };
    if (item.PrivateSwing is { IsDefault: true }) item.PrivateSwing = null;
    item.Boosts = StatText.List(incoming.Boosts);
    item.Passives = StatText.Names(incoming.Passives);
    item.ArmorClass = incoming.ArmorClass is >= 1 and <= 30 ? incoming.ArmorClass : null;
    if (incoming.MaterialOptions != null) item.MaterialOptions = incoming.MaterialOptions;
    // The internal name follows the display name only until the item has a mesh. After that it may
    // already be in a built mod and in saves, where renaming it would orphan existing copies.
    if (item.Fits.Count == 0) item.StatName = ProjectStore.MakeStatName(p, item);
    bridge.SyncMesh(item);
    store.Save(p);
    return p;
});

api.MapDelete("/projects/{id}/items/{itemId}", (string id, string itemId, ProjectStore store) =>
{
    var p = RequireProject(store, id);
    var item = RequireItem(p, itemId);
    p.Items.Remove(item);
    foreach (var race in p.Races.Where(r => r.BodyItemId == item.Id)) race.BodyItemId = null;
    foreach (var gear in p.Gear.Where(g => g.ModelItemId == item.Id)) gear.ModelItemId = null;
    store.Save(p);
    return p;
});

// ---- races

api.MapPost("/projects/{id}/races", (string id, RaceInput input, ProjectStore store, GameData game) =>
{
    var p = RequireProject(store, id);
    // Starts from Human unless told otherwise; the base race is chosen in the Race step.
    var all = game.GetPlayableRaces();
    var baseRace = all.FirstOrDefault(r => r.Id.Equals(input.BaseRaceId ?? "", StringComparison.OrdinalIgnoreCase))
                   ?? all.FirstOrDefault(r => !r.Custom && r.Name == "Human")
                   ?? all.FirstOrDefault()
                   ?? throw new UserError("No playable race was found in the game data to base the new one on.");
    var race = new ModRace
    {
        DisplayName = "New Race",
        Description = "",
        BaseRaceId = baseRace.Id,
        BaseRaceName = baseRace.Name
    };
    // Fixed at creation and prefixed with the mod folder so it cannot clash with another mod's race.
    var baseName = $"{p.Folder}_Race";
    var name = baseName;
    for (var n = 2; p.Races.Any(r => r.InternalName == name); n++) name = baseName + n;
    race.InternalName = name;
    p.Races.Add(race);
    store.Save(p);
    return p;
});

api.MapPut("/projects/{id}/races/{raceId}", (string id, string raceId, ModRace incoming, ProjectStore store, GameData game) =>
{
    var p = RequireProject(store, id);
    var race = p.Races.FirstOrDefault(r => r.Id == raceId) ?? throw new UserError("That race no longer exists.");
    if (!string.IsNullOrEmpty(incoming.BaseRaceId) && !incoming.BaseRaceId.Equals(race.BaseRaceId, StringComparison.OrdinalIgnoreCase))
    {
        var baseRace = game.GetPlayableRaces().FirstOrDefault(r => r.Id.Equals(incoming.BaseRaceId, StringComparison.OrdinalIgnoreCase))
                       ?? throw new UserError("That base race is not in the game data.");
        race.BaseRaceId = baseRace.Id;
        race.BaseRaceName = baseRace.Name;
    }
    race.DisplayName = string.IsNullOrWhiteSpace(incoming.DisplayName) ? race.DisplayName : incoming.DisplayName.Trim();
    race.Description = incoming.Description ?? "";
    if (race.ImportedId != null)
    {
        // A race of an adopted mod: its looks, size and body are the mod's own; its traits are always its own.
        incoming.CustomTraits = true;
        incoming.AllowPrivateParts = false;
        incoming.Scale = 0;
        incoming.StartBody = null;
    }
    // 0 is what a client that does not know the setting sends.
    if (incoming.Scale > 0) race.Scale = Math.Clamp(incoming.Scale, 0.3f, 3f);
    race.AllowPrivateParts = incoming.AllowPrivateParts;
    if (!string.IsNullOrEmpty(incoming.StartBody)) race.StartBody = incoming.StartBody;
    race.PrivateKind = incoming.PrivateKind is "penis" or "vulva" ? incoming.PrivateKind : "auto";
    // (the portrait is set through its own endpoint; an edit of the race must not drop it)
    race.CustomTraits = incoming.CustomTraits;
    if (!incoming.CustomTraits) race.Traits = null;
    else if (incoming.Traits != null)
    {
        race.Traits = new RaceTraits
        {
            Passives = incoming.Traits.Passives.Select(x => x.Trim()).Where(x => x.Length > 0).Distinct().ToList(),
            Boosts = (incoming.Traits.Boosts ?? "").Trim().Trim(';'),
            Selectors = (incoming.Traits.Selectors ?? "").Trim().Trim(';'),
            ExcludedGods = incoming.Traits.ExcludedGods.Distinct().ToList()
        };
    }
    else race.Traits ??= game.BaseRaceTraits(race.BaseRaceId);
    store.Save(p);
    return p;
});

// What a race looks like while it has no body of its own: its base race's model in full (body, head,
// that body's default hair and, when the race allows them, private parts).
api.MapGet("/projects/{id}/races/{raceId}/preview", (string id, string raceId, ProjectStore store, GameData game, InstalledMods installed) =>
{
    var p = RequireProject(store, id);
    var race = p.Races.FirstOrDefault(r => r.Id == raceId) ?? throw new UserError("That race no longer exists.");
    if (race.ImportedId != null)
    {
        // A race that came with an installed mod: drawn from the mod's own files.
        if (p.Adopted == null) return new PreviewInfo { Message = "This race came with a mod that is no longer tied to the project." };
        try { return installed.RacePreview(p.Adopted.Pak, race.ImportedId); }
        catch (UserError e) { return new PreviewInfo { Message = e.Message }; }
    }
    // The bodies a player can pick for the base race, each wearing one of the game's equipment bodies.
    var bodies = game.GetPlayableRaces().FirstOrDefault(r => r.Id.Equals(race.BaseRaceId, StringComparison.OrdinalIgnoreCase))?.Bodies
        .Where(b => b.Available && b.EquipmentRace != null).Select(b => b.EquipmentRace!).Distinct().ToList() ?? new List<string>();
    var bodyKey = bodies.FirstOrDefault(b => b == race.StartBody) ?? bodies.FirstOrDefault();
    if (bodyKey == null) return new PreviewInfo { Message = $"No body of {race.BaseRaceName} could be read from the game files." };
    var info = new PreviewInfo { BodyUrl = Files.CacheUrl(game.GetBodyGlb(bodyKey)) };
    if (game.GetHeadGlb(bodyKey) is { } head) info.HeadUrl = Files.CacheUrl(head);
    if (game.GetIdleAnimationGlb(bodyKey) is { } idle) info.AnimationUrl = Files.CacheUrl(idle);
    info.AnimationBody = bodyKey;
    foreach (var slot in race.AllowPrivateParts ? new[] { "Hair", "Private Parts" } : new[] { "Hair" })
    {
        try
        {
            if (game.DefaultSlotVisual(bodyKey, race.BaseRaceId, slot) is { } visual)
                (slot == "Private Parts" ? info.PrivateUrls : info.ExtraUrls).Add(Files.CacheUrl(game.GetVisualGlb(visual)));
        }
        catch (UserError) { }
    }
    if (game.GetSplatterPng() is { } splatter) info.SplatterUrl = Files.CacheUrl(splatter);
    return info;
});

// A race's own portrait icon, from a view of the character or an image file.
api.MapPost("/projects/{id}/races/{raceId}/portrait", (string id, string raceId, IconUpload upload, ProjectStore store) =>
{
    var p = RequireProject(store, id);
    var race = p.Races.FirstOrDefault(r => r.Id == raceId) ?? throw new UserError("That race no longer exists.");
    var comma = upload.DataUrl.IndexOf(',');
    if (!upload.DataUrl.StartsWith("data:image/") || comma < 0) throw new UserError("Expected an image.");
    byte[] bytes;
    try { bytes = Convert.FromBase64String(upload.DataUrl[(comma + 1)..]); }
    catch (FormatException) { throw new UserError("The image data could not be read."); }
    Icons.SavePortrait(bytes, store.PortraitPath(p, race));
    race.PortraitVersion = DateTime.UtcNow.Ticks;
    store.Save(p);
    return p;
});
api.MapDelete("/projects/{id}/races/{raceId}/portrait", (string id, string raceId, ProjectStore store) =>
{
    var p = RequireProject(store, id);
    var race = p.Races.FirstOrDefault(r => r.Id == raceId) ?? throw new UserError("That race no longer exists.");
    var path = store.PortraitPath(p, race);
    if (File.Exists(path)) File.Delete(path);
    race.PortraitVersion = 0;
    store.Save(p);
    return p;
});

// The mod's own gods, replaced as a whole list (ids and text handles of kept gods stay the same).
api.MapPut("/projects/{id}/gods", (string id, List<ModGod> incoming, ProjectStore store) =>
{
    var p = RequireProject(store, id);
    var kept = new List<ModGod>();
    foreach (var g in incoming)
    {
        var god = p.Gods.FirstOrDefault(x => x.Id == g.Id) ?? new ModGod();
        god.DisplayName = string.IsNullOrWhiteSpace(g.DisplayName) ? "New God" : g.DisplayName.Trim();
        god.Description = g.Description ?? "";
        if (!kept.Contains(god)) kept.Add(god);
    }
    // A god that is gone cannot stay excluded.
    var gone = p.Gods.Select(g => g.Id).Except(kept.Select(g => g.Id)).ToHashSet();
    p.Gods = kept;
    foreach (var race in p.Races) race.Traits?.ExcludedGods.RemoveAll(gone.Contains);
    store.Save(p);
    return p;
});

// The mod's own racial traits, replaced as a whole list (ids, stat names and text handles of kept traits stay the same).
api.MapPut("/projects/{id}/traits", (string id, List<ModTrait> incoming, ProjectStore store) =>
{
    var p = RequireProject(store, id);
    // Text that ends up inside a quoted stats value: no quotes or line breaks.
    static string Clean(string? s) => (s ?? "").Replace("\"", "").Replace("\r", " ").Replace("\n", " ").Trim();
    var kept = new List<ModTrait>();
    foreach (var t in incoming)
    {
        var trait = p.Traits.FirstOrDefault(x => x.Id == t.Id) ?? new ModTrait();
        trait.DisplayName = string.IsNullOrWhiteSpace(t.DisplayName) ? "New Trait" : t.DisplayName.Trim();
        trait.Description = (t.Description ?? "").Trim();
        trait.Boosts = string.Join(";", Clean(t.Boosts).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        var icon = Clean(t.Icon);
        // (a trait that came with a mod keeps the icon it has, which may be none)
        trait.Icon = icon.All(c => char.IsLetterOrDigit(c) || c == '_') && (icon.Length > 0 || trait.Imported != null) ? icon : "PassiveFeature_Generic_Magical";
        if (trait.StatName.Length == 0)
        {
            var baseName = $"{p.Folder}_Trait_{Names.Pascal(trait.DisplayName)}";
            var name = baseName;
            for (var n = 2; p.Traits.Concat(kept).Any(x => x.StatName == name); n++) name = baseName + n;
            trait.StatName = name;
        }
        if (!kept.Contains(trait)) kept.Add(trait);
    }
    // A trait that is gone cannot stay on a race.
    var gone = p.Traits.Select(t => t.StatName).Except(kept.Select(t => t.StatName)).ToHashSet();
    p.Traits = kept;
    foreach (var race in p.Races) race.Traits?.Passives.RemoveAll(gone.Contains);
    store.Save(p);
    return p;
});

// Gear, feats and spells: each list is replaced as a whole; ids, internal names and text handles of kept entries stay.
api.MapPut("/projects/{id}/gear", (string id, List<ModGear> incoming, ProjectStore store, GameData game) =>
{
    var p = RequireProject(store, id);
    var kept = new List<ModGear>();
    foreach (var g in incoming)
    {
        if (!GameData.IsGearKind(g.Kind)) continue;
        var gear = p.Gear.FirstOrDefault(x => x.Id == g.Id) ?? new ModGear();
        gear.Kind = g.Kind;
        gear.DisplayName = string.IsNullOrWhiteSpace(g.DisplayName) ? "New Item" : g.DisplayName.Trim();
        gear.Description = (g.Description ?? "").Trim();
        gear.Rarity = new[] { "Common", "Uncommon", "Rare", "VeryRare", "Legendary" }.Contains(g.Rarity) ? g.Rarity : "Uncommon";
        gear.Price = g.Price is > 0 ? Math.Min(g.Price.Value, 1_000_000) : null;
        var stats = game.GearStats(gear.Kind);
        if (stats.Entries.ContainsKey(g.BaseStat ?? ""))
        {
            gear.BaseStat = g.BaseStat!;
            gear.BaseName = (g.BaseName ?? "").Trim();
            gear.BaseIcon = g.BaseIcon;
        }
        gear.KeepBasePowers = g.KeepBasePowers;
        gear.Boosts = StatText.List(g.Boosts);
        gear.Passives = StatText.Names(g.Passives);
        gear.Damage = StatText.IsDice(StatText.Clean(g.Damage)) ? StatText.Clean(g.Damage) : "";
        gear.DamageType = StatText.Clean(g.DamageType).All(char.IsLetter) ? StatText.Clean(g.DamageType) : "";
        gear.Enchantment = Math.Clamp(g.Enchantment, 0, 3);
        gear.ArmorClass = g.ArmorClass is >= 1 and <= 30 ? g.ArmorClass : null;
        gear.Spawn = g.Spawn ?? new SpawnOptions();
        // A model lined up with one game item does not fit another kind of gear.
        if (gear.ModelItemId != null && p.Items.FirstOrDefault(i => i.Id == gear.ModelItemId) is { } modelItem) modelItem.DisplayName = gear.DisplayName;
        if (gear.StatName.Length == 0)
            gear.StatName = Unique($"{p.Folder.ToUpperInvariant()}_Gear_{Names.Pascal(gear.DisplayName)}",
                n => p.Gear.Concat(kept).Any(x => x.StatName == n) || p.Items.Any(x => x.StatName == n));
        if (!kept.Contains(gear)) kept.Add(gear);
    }
    // The model of a piece of gear that is gone goes with it.
    var orphaned = p.Gear.Except(kept).Select(g => g.ModelItemId).Where(m => m != null).ToHashSet();
    p.Items.RemoveAll(i => orphaned.Contains(i.Id));
    p.Gear = kept;
    store.Save(p);
    return p;
});

// A model of its own for a weapon, a shield or an instrument: an item of kind Prop that goes through Blender and the preview.
api.MapPost("/projects/{id}/gear/{gearId}/model", (string id, string gearId, ProjectStore store, GameData game) =>
{
    var p = RequireProject(store, id);
    var gear = p.Gear.FirstOrDefault(g => g.Id == gearId) ?? throw new UserError("That item is no longer in the mod. Save the items first.");
    if (!GameData.GearTakesModel(gear.Kind)) throw new UserError("Only weapons, shields and instruments take a model here. Clothing and armour are made under “Choose What to Make”.");
    if (game.StockPropOf(gear.Kind, gear.BaseStat) == null)
        throw new UserError("Pick the game item it is a copy of first: its grip and size are what the new model is lined up with.");
    if (gear.ModelItemId == null || p.Items.All(i => i.Id != gear.ModelItemId))
    {
        var item = new ModItem { Kind = ItemKind.Prop, DisplayName = gear.DisplayName };
        item.StatName = gear.StatName + "_Model";
        item.Spawn = new SpawnOptions { TutorialChest = false, DebugSpell = false };
        p.Items.Add(item);
        gear.ModelItemId = item.Id;
        store.Save(p);
    }
    return p;
});
api.MapDelete("/projects/{id}/gear/{gearId}/model", (string id, string gearId, ProjectStore store) =>
{
    var p = RequireProject(store, id);
    var gear = p.Gear.FirstOrDefault(g => g.Id == gearId) ?? throw new UserError("That item is no longer in the mod.");
    p.Items.RemoveAll(i => i.Id == gear.ModelItemId);
    gear.ModelItemId = null;
    store.Save(p);
    return p;
});

api.MapPut("/projects/{id}/feats", (string id, List<ModFeat> incoming, ProjectStore store) =>
{
    var p = RequireProject(store, id);
    var kept = new List<ModFeat>();
    foreach (var x in incoming)
    {
        var feat = p.Feats.FirstOrDefault(o => o.Id == x.Id) ?? new ModFeat();
        feat.DisplayName = string.IsNullOrWhiteSpace(x.DisplayName) ? "New Feat" : x.DisplayName.Trim();
        feat.Description = (x.Description ?? "").Trim();
        feat.Boosts = StatText.List(x.Boosts);
        feat.Passives = StatText.Names(x.Passives);
        feat.Repeatable = x.Repeatable;
        if (feat.StatName.Length == 0)
            feat.StatName = Unique($"{p.Folder}_Feat_{Names.Pascal(feat.DisplayName)}", n => p.Feats.Concat(kept).Any(o => o.StatName == n));
        if (!kept.Contains(feat)) kept.Add(feat);
    }
    p.Feats = kept;
    store.Save(p);
    return p;
});

api.MapPut("/projects/{id}/spells", (string id, List<ModSpell> incoming, ProjectStore store, GameData game) =>
{
    var p = RequireProject(store, id);
    var kept = new List<ModSpell>();
    foreach (var s in incoming)
    {
        var spell = p.Spells.FirstOrDefault(o => o.Id == s.Id) ?? new ModSpell();
        spell.DisplayName = string.IsNullOrWhiteSpace(s.DisplayName) ? "New Spell" : s.DisplayName.Trim();
        spell.Description = (s.Description ?? "").Trim();
        if (game.SpellStats.Entries.ContainsKey(s.BaseSpell ?? ""))
        {
            spell.BaseSpell = s.BaseSpell!;
            spell.BaseName = (s.BaseName ?? "").Trim();
            spell.BaseIcon = s.BaseIcon;
        }
        spell.Cooldown = new[] { "keep", "none", "OncePerTurn", "OncePerCombat", "OncePerShortRest", "OncePerRest" }.Contains(s.Cooldown) ? s.Cooldown : "keep";
        spell.Cost = new[] { "keep", "action", "bonus", "free" }.Contains(s.Cost) ? s.Cost : "keep";
        spell.NoSpellSlot = s.NoSpellSlot;
        spell.Damage = StatText.IsDice(StatText.Clean(s.Damage)) ? StatText.Clean(s.Damage) : "";
        spell.DamageType = StatText.Clean(s.DamageType).All(char.IsLetter) ? StatText.Clean(s.DamageType) : "";
        spell.Range = s.Range is > 0 and <= 100 ? s.Range : null;
        if (spell.StatName.Length == 0 && spell.BaseSpell.Length > 0)
        {
            // The game's own spells start with their kind (Projectile_, Target_…); the new one does too.
            var kind = game.SpellStats.Resolve(game.SpellStats.Entries[spell.BaseSpell], "SpellType") ?? "Target";
            spell.StatName = Unique($"{kind}_{p.Folder}_{Names.Pascal(spell.DisplayName)}", n => p.Spells.Concat(kept).Any(o => o.StatName == n));
        }
        if (!kept.Contains(spell)) kept.Add(spell);
    }
    p.Spells = kept;
    store.Save(p);
    return p;
});

// Classes and subclasses: made as a copy of a game one, then edited as a whole list.
api.MapGet("/game/classes", (GameData game) => game.GameClasses());
api.MapPost("/projects/{id}/classes", (string id, ClassInput input, ProjectStore store, GameData game) =>
{
    var p = RequireProject(store, id);
    var stock = game.DescribeClass(input.BaseId ?? "") ?? throw new UserError("Pick a class or subclass of the game to start from.");
    ModClass Make(GameClass from, string parentId, string parentName, string name)
    {
        var c = new ModClass
        {
            Subclass = from.ParentId != null,
            DisplayName = name,
            Description = from.Description,
            BaseId = from.Id,
            BaseName = from.Name,
            ParentId = parentId,
            ParentName = parentName,
            Levels = game.ClassLevels(from.Id)
        };
        c.InternalName = Unique($"{p.Folder}_{Names.Pascal(name)}", n => p.Classes.Any(x => x.InternalName == n));
        p.Classes.Add(c);
        return c;
    }
    if (stock.ParentId != null)
    {
        // A subclass: of the game class its original belongs to, unless one of the mod's classes is named.
        var own = p.Classes.FirstOrDefault(c => !c.Subclass && c.Id == input.ParentId);
        Make(stock, own?.Id ?? stock.ParentId, own?.DisplayName ?? stock.ParentName, "New " + stock.Name);
    }
    else
    {
        var made = Make(stock, "", "", "New " + stock.Name);
        // A class needs subclasses of its own; the game's belong to the class that was copied.
        if (input.WithSubclasses ?? true)
            foreach (var sub in game.GameClasses().Where(s => string.Equals(s.ParentId, stock.Id, StringComparison.OrdinalIgnoreCase)))
                Make(sub, made.Id, made.DisplayName, sub.Name);
    }
    store.Save(p);
    return p;
});
api.MapPut("/projects/{id}/classes", (string id, List<ModClass> incoming, ProjectStore store) =>
{
    var p = RequireProject(store, id);
    var kept = new List<ModClass>();
    foreach (var c in incoming)
    {
        var mine = p.Classes.FirstOrDefault(x => x.Id == c.Id);
        if (mine == null || kept.Contains(mine)) continue; // classes are added with POST, from a game class
        mine.DisplayName = string.IsNullOrWhiteSpace(c.DisplayName) ? mine.DisplayName : c.DisplayName.Trim();
        mine.Description = (c.Description ?? "").Trim();
        if (!mine.Subclass)
        {
            mine.BaseHp = c.BaseHp is >= 1 and <= 100 ? c.BaseHp : null;
            mine.HpPerLevel = c.HpPerLevel is >= 1 and <= 100 ? c.HpPerLevel : null;
        }
        mine.Levels = (c.Levels ?? new()).Where(l => l.Level is >= 1 and <= 20).GroupBy(l => l.Level).Select(g => g.Last()).OrderBy(l => l.Level)
            .Select(l => new ClassLevel
            {
                Level = l.Level,
                Passives = StatText.Names(l.Passives),
                Boosts = StatText.List(l.Boosts),
                Selectors = StatText.List(l.Selectors),
                PassivesRemoved = StatText.List(l.PassivesRemoved)
            }).ToList();
        kept.Add(mine);
    }
    // A class that is gone takes its subclasses with it.
    kept.RemoveAll(c => c.Subclass && p.Classes.Any(x => !x.Subclass && x.Id == c.ParentId) && kept.All(x => x.Id != c.ParentId));
    foreach (var c in kept.Where(c => c.Subclass))
        if (kept.FirstOrDefault(x => !x.Subclass && x.Id == c.ParentId) is { } parent) c.ParentName = parent.DisplayName;
    p.Classes = kept;
    store.Save(p);
    return p;
});

api.MapGet("/game/dyes", (string? q, GameData game) => game.GameDyes(q ?? ""));

// Voices: the game's player voices and their lines, and the mod's own voices with recorded lines.
api.MapGet("/game/voices", (GameData game) => game.Voices());
api.MapGet("/game/voices/{voiceId}/lines", (string voiceId, GameData game) =>
{
    var voice = game.Voices().FirstOrDefault(v => v.Id.Equals(voiceId, StringComparison.OrdinalIgnoreCase)) ?? throw new UserError("That voice is not in the game.");
    return game.VoiceLines(voice.SpeakerId);
});
// The game's own recording of a line, as sound the page can play (needs the decoder, fetched when the user asks).
api.MapGet("/tools/model-reader", () => new { installed = ModelReader.Installed, source = ModelReader.Source });
api.MapPost("/tools/model-reader", async () =>
{
    await ModelReader.Install();
    return new { installed = ModelReader.Installed, source = ModelReader.Source };
});
api.MapGet("/tools/sound", () => new { installed = SoundTool.Installed, source = SoundTool.Source });
api.MapPost("/tools/sound", async () =>
{
    await SoundTool.Install();
    return new { installed = SoundTool.Installed, source = SoundTool.Source };
});
api.MapGet("/game/voices/{voiceId}/lines/{handle}/sound", (string voiceId, string handle, GameData game) =>
{
    var voice = game.Voices().FirstOrDefault(v => v.Id.Equals(voiceId, StringComparison.OrdinalIgnoreCase)) ?? throw new UserError("That voice is not in the game.");
    var (name, read) = game.VoiceSound(voice.SpeakerId, handle);
    return Results.File(SoundTool.ToWav(name, read), "audio/wav");
});
api.MapPut("/projects/{id}/voices", (string id, List<ModVoice> incoming, ProjectStore store, GameData game) =>
{
    var p = RequireProject(store, id);
    var stock = game.Voices();
    var kept = new List<ModVoice>();
    foreach (var v in incoming)
    {
        var voice = p.Voices.FirstOrDefault(x => x.Id == v.Id) ?? new ModVoice();
        voice.DisplayName = string.IsNullOrWhiteSpace(v.DisplayName) ? "New Voice" : v.DisplayName.Trim();
        voice.Spell = v.Spell;
        voice.ReplaceBase = v.ReplaceBase;
        // The voice it starts from is fixed once it has recordings: they belong to that voice's lines.
        if (voice.Lines.Count == 0 || voice.BaseVoiceId.Length == 0)
        {
            if (!stock.Any(s => s.Id.Equals(v.BaseVoiceId, StringComparison.OrdinalIgnoreCase))) throw new UserError("Pick the game voice this one starts from.");
            voice.BaseVoiceId = v.BaseVoiceId;
        }
        if (!kept.Contains(voice)) kept.Add(voice);
    }
    p.Voices = kept;
    store.Save(p);
    return p;
});
api.MapPut("/projects/{id}/voices/{voiceId}/lines/{handle}", async (string id, string voiceId, string handle, HttpRequest request, ProjectStore store) =>
{
    var p = RequireProject(store, id);
    var voice = p.Voices.FirstOrDefault(v => v.Id == voiceId) ?? throw new UserError("That voice is not in this mod any more.");
    if (!VoiceAudio.IsHandle(handle)) throw new UserError("That is not one of the game's lines.");
    using var ms = new MemoryStream();
    await request.Body.CopyToAsync(ms);
    if (ms.Length > 40_000_000) throw new UserError("The recording is too large.");
    var wave = VoiceAudio.ReadWav(ms.ToArray());
    var path = VoiceAudio.RecordingPath(store.ProjectDir(p), voice, handle);
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    File.WriteAllBytes(path, VoiceAudio.ToWav(wave));
    voice.Lines[handle] = new ModVoiceLine { Seconds = wave.Seconds, UpdatedAt = DateTime.UtcNow };
    store.Save(p);
    return p;
});
api.MapDelete("/projects/{id}/voices/{voiceId}/lines/{handle}", (string id, string voiceId, string handle, ProjectStore store) =>
{
    var p = RequireProject(store, id);
    var voice = p.Voices.FirstOrDefault(v => v.Id == voiceId) ?? throw new UserError("That voice is not in this mod any more.");
    if (!VoiceAudio.IsHandle(handle)) throw new UserError("That is not one of the game's lines.");
    if (voice.Lines.Remove(handle))
    {
        var path = VoiceAudio.RecordingPath(store.ProjectDir(p), voice, handle);
        if (File.Exists(path)) File.Delete(path);
        store.Save(p);
    }
    return p;
});
api.MapPut("/projects/{id}/dyes", (string id, List<ModDye> incoming, ProjectStore store, GameData game) =>
{
    var p = RequireProject(store, id);
    var known = game.GameDyes("").ToDictionary(d => d.Stat);
    var kept = new List<ModDye>();
    foreach (var d in incoming)
    {
        var dye = p.Dyes.FirstOrDefault(x => x.Id == d.Id) ?? new ModDye();
        dye.DisplayName = string.IsNullOrWhiteSpace(d.DisplayName) ? "New Dye" : d.DisplayName.Trim();
        dye.Description = (d.Description ?? "").Trim();
        dye.Rarity = d.Rarity is "Uncommon" or "Rare" or "VeryRare" ? d.Rarity : "Uncommon";
        if (known.TryGetValue(d.BaseStat ?? "", out var stock))
        {
            dye.BaseStat = stock.Stat;
            dye.BaseName = stock.Name;
            dye.BaseIcon = stock.Icon;
            // Every colour the game's set has, the given one where there is one.
            dye.Colors = stock.Colors.ToDictionary(c => c.Key, c =>
                d.Colors != null && d.Colors.TryGetValue(c.Key, out var rgb) && rgb is { Length: 3 }
                    ? rgb.Select(v => Math.Clamp(float.IsFinite(v) ? v : 0f, 0f, 1f)).ToArray()
                    : c.Value);
        }
        dye.Spawn = d.Spawn ?? new SpawnOptions();
        if (dye.StatName.Length == 0)
            dye.StatName = Unique($"{p.Folder.ToUpperInvariant()}_Dye_{Names.Pascal(dye.DisplayName)}", n => p.Dyes.Concat(kept).Any(x => x.StatName == n));
        if (!kept.Contains(dye)) kept.Add(dye);
    }
    p.Dyes = kept;
    store.Save(p);
    return p;
});

api.MapGet("/game/gear", (string kind, string? q, GameData game) =>
    GameData.IsGearKind(kind) ? game.FindGear(kind, q ?? "") : new List<GearBase>());
api.MapGet("/game/spells", (string? q, GameData game) => game.FindSpells(q ?? ""));

api.MapDelete("/projects/{id}/races/{raceId}", (string id, string raceId, ProjectStore store) =>
{
    var p = RequireProject(store, id);
    p.Races.RemoveAll(r => r.Id == raceId);
    p.Items.RemoveAll(i => i.Kind == ItemKind.Body && i.RaceId == raceId);
    store.Save(p);
    return p;
});

// A race's own body: an item of kind Body that goes through Blender and the preview like clothing does.
api.MapPost("/projects/{id}/races/{raceId}/body", (string id, string raceId, ProjectStore store) =>
{
    var p = RequireProject(store, id);
    var race = p.Races.FirstOrDefault(r => r.Id == raceId) ?? throw new UserError("That race no longer exists.");
    if (race.BodyItemId == null || p.Items.All(i => i.Id != race.BodyItemId))
    {
        var item = new ModItem
        {
            Kind = ItemKind.Body,
            RaceId = race.Id,
            DisplayName = $"{race.DisplayName} body",
            Spawn = new SpawnOptions { TutorialChest = false, DebugSpell = false }
        };
        item.StatName = ProjectStore.MakeStatName(p, item);
        p.Items.Add(item);
        race.BodyItemId = item.Id;
        store.Save(p);
    }
    return p;
});

// The game's animations of a body, for the preview's animation selector.
// race = "<project id>:<race id>" of the race being previewed: its romance-scenes setting decides what is listed.
bool Romance(string? race, ProjectStore store)
{
    var parts = (race ?? "").Split(':');
    return parts.Length == 2 && store.Get(parts[0])?.Races.FirstOrDefault(r => r.Id == parts[1])?.RomanceScenes == true;
}
api.MapGet("/game/animations", (string body, string? race, GameData game, ProjectStore store) =>
{
    GameData.WithRomance = Romance(race, store);
    return game.BodyAnimations(body).Select(a => new { id = a.Id, label = a.Label, featured = a.Featured, kind = a.Kind, rig = a.Rig, scene = a.Scene }).ToList();
});
api.MapPut("/projects/{id}/races/{raceId}/romance-scenes", (string id, string raceId, bool on, ProjectStore store) =>
{
    var p = RequireProject(store, id);
    var r = p.Races.FirstOrDefault(x => x.Id == raceId) ?? throw new UserError("That race no longer exists.");
    r.RomanceScenes = on;
    store.Save(p);
    return p;
});
api.MapGet("/game/animation", (string body, string id, string? fix, string? race, GameData game, ProjectStore store) =>
{
    GameData.WithRomance = Romance(race, store);
    // With amounts ("shoulders:85,elbows:90"): the animation as corrected for a race.
    var amounts = AnimationFixer.Clean((fix ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split(':'))
        .Where(x => x.Length == 2 && int.TryParse(x[1], out _)).GroupBy(x => x[0]).ToDictionary(x => x.Key, x => int.Parse(x.First()[1])));
    return new { url = Files.CacheUrl(amounts.Count == 0 ? game.BodyAnimationGlb(body, id) : game.FixedAnimationGlb(body, id, amounts)) };
});
// The other characters of a cutscene clip, as plain bodies playing their own clips of the same shot.
api.MapGet("/game/scene-partners", (string body, string id, string? race, GameData game, ProjectStore store) =>
{
    GameData.WithRomance = Romance(race, store);
    // The game's own cast and staging when its cutscenes have been read; plain stand-ins found by name otherwise.
    var heldAt = new List<string>();
    var things = new List<GameData.SceneProp>();
    List<object>? partners = null;
    if (game.CutsceneState().Ready)
    {
        var cast = game.SceneCharacters(body, id, heldAt, things);
        if (cast.Count > 0)
            partners = cast.Select(x => (object)new
            {
                role = x.Name, rig = x.Rig, real = true, modelUrls = x.ModelGlbs.Select(Files.CacheUrl), animationUrl = Files.CacheUrl(x.AnimationGlb),
                position = x.Position, yaw = x.Yaw, rate = x.Rate, offset = x.Offset
            }).ToList();
    }
    partners ??= game.ScenePartners(body, id).Select(x => (object)new
    {
        role = x.Role, rig = x.Rig, real = false, modelUrls = new[] { Files.CacheUrl(x.BodyGlb) }.Concat(x.WearGlbs.Select(Files.CacheUrl)), animationUrl = Files.CacheUrl(x.AnimationGlb),
        position = x.Shared ? new[] { 0f, 0f, 0f } : null, yaw = 0f
    }).ToList();
    // heldAt: the bones of the player the scene pins an item to; props: the scene's things themselves
    var props = things.Select(t => new { name = t.Name, url = t.ModelGlb == null ? null : Files.CacheUrl(t.ModelGlb), bone = t.Bone, holder = t.Holder, position = t.Position, turn = t.Turn });
    return new { partners, heldAt, props };
});
// Game models to put in the character's hand in the preview (the same ones the Blender add-on offers).
api.MapGet("/game/models", (string? q, GameData game) => game.FindModels(q ?? "").Take(60).Select(m => new { id = m.Id, name = m.Name, label = m.Label }));
api.MapGet("/game/model", (string id, GameData game) =>
{
    var model = game.ModelByIdOrName(id) ?? throw new UserError("That model is not on offer.");
    return new { url = Files.CacheUrl(game.GetVisualGlb(model.Id)), name = model.Name };
});
// Reading every cutscene of the game, once: asked for by the Animations panel, which then follows its progress.
api.MapGet("/debug/scene-cast", (string body, string id, GameData game) =>
{
    game.CutsceneState();
    GameData.WithRomance = false;
    game.SceneTrace = new List<string>();
    try
    {
        var things = new List<GameData.SceneProp>();
        var cast = game.SceneCharacters(body, id, null, things);
        return new { cast = cast.Select(c => c.Name), props = things, trace = game.SceneTrace };
    }
    finally { game.SceneTrace = null; }
});
api.MapGet("/game/cutscene-index", (bool? start, GameData game) =>
{
    if (start == true) game.StartCutsceneIndex();
    return game.CutsceneState();
});
// What the game logged in the last minutes (the debug log scripts of a mod with Debug spawn on).
api.MapGet("/game/debug-log", (string body, string? race, GameData game, ProjectStore store) =>
{
    GameData.WithRomance = Romance(race, store);
    game.CutsceneState();
    return game.DebugLog(body).Select(e => new
    {
        e.SecondsAgo, e.Kind, e.Text, e.Clips, e.Mark,
        items = (e.Items ?? new()).Select(i => new { i.Who, i.Whose, i.Slot, i.Name, url = i.Model == null ? null : Files.CacheUrl(i.Model) })
    });
});
api.MapGet("/game/animation-groups", () => AnimationFixer.Groups.Select(g => new { key = g.Key, label = g.Label }));
// A race's corrected animations, replaced as a whole list.
api.MapPut("/projects/{id}/races/{raceId}/animation-fixes", (string id, string raceId, List<AnimationFix> incoming, ProjectStore store) =>
{
    var p = RequireProject(store, id);
    var race = p.Races.FirstOrDefault(r => r.Id == raceId) ?? throw new UserError("That race no longer exists.");
    var kept = new List<AnimationFix>();
    foreach (var x in incoming)
    {
        var amounts = AnimationFixer.Clean(x.Amounts);
        if (string.IsNullOrWhiteSpace(x.Animation) || amounts.Count == 0 || kept.Any(k => k.Animation.Equals(x.Animation, StringComparison.OrdinalIgnoreCase))) continue;
        var fix = race.AnimationFixes.FirstOrDefault(k => k.Animation.Equals(x.Animation, StringComparison.OrdinalIgnoreCase)) ?? new AnimationFix { Animation = x.Animation };
        fix.Label = string.IsNullOrWhiteSpace(x.Label) ? Path.GetFileNameWithoutExtension(x.Animation) : x.Label;
        fix.Amounts = amounts;
        kept.Add(fix);
    }
    race.AnimationFixes = kept;
    store.Save(p);
    return p;
});
api.MapGet("/blender/animations", (string token, string body, BlenderBridge bridge) => bridge.Animations(token, body));
api.MapGet("/blender/animation", (string token, string body, string id, BlenderBridge bridge) => bridge.Animation(token, body, id));
api.MapGet("/blender/base", (string token, string key, BlenderBridge bridge) => bridge.BaseFiles(token, key));
api.MapGet("/blender/models", (string token, string? q, BlenderBridge bridge) => bridge.Models(token, q ?? ""));
api.MapGet("/blender/model", (string token, string id, BlenderBridge bridge) => bridge.Model(token, id));
api.MapGet("/debug/models", (string? q, GameData game) => new { total = game.ModelCount, models = game.FindModels(q ?? "", 400) });

// ---- game data

api.MapGet("/game/catalog", (GameData game) =>
{
    var catalog = game.GetCatalog();
    // Discovering races can add equipment bodies that mods define, so it runs before the catalog is sent.
    catalog.PlayableRaces = game.GetPlayableRaces();
    return catalog;
});
api.MapGet("/game/items", (string kind, string? q, GameData game) =>
    Enum.TryParse<ItemKind>(kind, ignoreCase: true, out var k)
        ? game.FindItems(k, q ?? "")
        : throw new UserError($"Unknown item type “{kind}”."));

// Saved games, and the clothing and armour each party member of one carries (for picking an item to fit).
api.MapGet("/game/saves", () => GameData.Saves());
api.MapGet("/game/saves/{id}/party", (string id, GameData game) => game.SaveParty(id));
api.MapGet("/game/saves/{id}/image", (string id) =>
    GameData.SaveImage(id) is { } image ? Results.File(image, "image/webp") : Results.NotFound());

api.MapGet("/game/material-shaders", (GameData game) =>
    game.MaterialTemplates.OrderBy(m => m.Key).Select(m => new
    {
        shader = m.Key,
        example = m.Value.Str("Name"),
        maskEnabled = m.Value.Kids("Texture2DParameters").Any(t => t.Str("ParameterName") == "MSKColor" && t.Str("Enabled") == "True"),
        textures = m.Value.Kids("Texture2DParameters").Select(t => t.Str("ParameterName")).Where(n => !string.IsNullOrEmpty(n)),
        scalars = m.Value.Kids("ScalarParameters").Select(t => t.Str("ParameterName"))
    }));

// Developer aid: find a resource (texture, material, visual) by id across every content bank.
api.MapGet("/debug/resource/{id}", (string id, GameData game) =>
{
    // Arrays are shown in full when short, else as their length and first values.
    static string? Show(LSLib.LS.Node n, string k) => n.Attributes[k].Value switch
    {
        byte[] b => $"bytes[{b.Length}] " + Convert.ToHexString(b.AsSpan(0, Math.Min(b.Length, 20000))),
        float[] f => "[" + string.Join(", ", f) + "]",
        _ => n.Str(k)
    };
    static List<object> Dump(LSLib.LS.Node n) => n.Children.SelectMany(c => c.Value).Select(c => (object)new
    {
        name = c.Name,
        attributes = c.Attributes.Keys.ToDictionary(k => k, k => Show(c, k)),
        children = Dump(c)
    }).ToList();

    var hits = new List<object>();
    foreach (var path in game.Files.Find(f => f.Contains("/Content/", StringComparison.OrdinalIgnoreCase) && f.EndsWith(".lsf", StringComparison.OrdinalIgnoreCase)).ToList())
    {
        LSLib.LS.Resource res;
        try { res = game.Files.LoadResource(path); }
        catch { continue; }
        foreach (var (regionName, region) in res.Regions)
        {
            foreach (var node in region.Kids("Resource"))
            {
                if (!string.Equals(node.Str("ID"), id, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(node.Str("Name"), id, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(Path.GetFileNameWithoutExtension(node.Str("SourceFile") ?? ""), id, StringComparison.OrdinalIgnoreCase)) continue;
                hits.Add(new
                {
                    bank = regionName,
                    file = path,
                    attributes = node.Attributes.Keys.ToDictionary(k => k, k => Show(node, k)),
                    children = Dump(node)
                });
            }
        }
    }
    return hits;
});

api.MapGet("/debug/template/{id}", (string id, GameData game) =>
{
    static object Dump(LSLib.LS.Node n) => new
    {
        name = n.Name,
        attributes = n.Attributes.Keys.ToDictionary(k => k, k => n.Str(k)),
        types = n.Attributes.ToDictionary(a => a.Key, a => a.Value.Type.ToString()),
        children = n.Children.SelectMany(c => c.Value).Select(Dump).ToList()
    };
    var node = game.Templates.TryGetValue(id, out var t) ? t : game.CharacterTemplateNode(id);
    return node != null ? Results.Ok(Dump(node)) : Results.NotFound();
});

api.MapGet("/debug/presets/{raceId}", (string raceId, GameData game) =>
    game.RacePresets(raceId).Select(p => p.Attributes.Keys.ToDictionary(k => k, k => p.Str(k))));

api.MapGet("/debug/bone", (string? body, string? path, string bone, GameData game) =>
{
    var root = LSLib.Granny.GR2Utils.LoadModel(path ?? game.GetSkeletonGr2(body!));
    var bones = root.Skeletons[0].Bones;
    foreach (var b in bones) b.UpdateWorldTransform(bones);
    var hit = bones.First(b => b.Name == bone);
    var w = hit.WorldTransform;
    return new
    {
        world = new[] { w.M41, w.M42, w.M43 },
        axisX = new[] { w.M11, w.M12, w.M13 },
        local = new[] { hit.Transform.Translation.X, hit.Transform.Translation.Y, hit.Transform.Translation.Z },
        flags = hit.Transform.Flags,
        parent = hit.ParentIndex >= 0 ? bones[hit.ParentIndex].Name : null,
        extended = hit.ExtendedData?.GetType().Name,
        count = bones.Count,
        skeletons = root.Skeletons.Count,
        models = root.Models?.Count,
        skeletonName = root.Skeletons[0].Name
    };
});

static float InvErr(OpenTK.Mathematics.Matrix4 w, float[] inv)
{
    var m = new OpenTK.Mathematics.Matrix4(inv[0], inv[1], inv[2], inv[3], inv[4], inv[5], inv[6], inv[7], inv[8], inv[9], inv[10], inv[11], inv[12], inv[13], inv[14], inv[15]);
    var p = w * m;
    var e = 0f;
    for (var r = 0; r < 4; r++) for (var c = 0; c < 4; c++) e = Math.Max(e, Math.Abs(p[r, c] - (r == c ? 1f : 0f)));
    return e;
}

// Paint body regions on the meshes named Body of a .glb (as a send of a race's body does) and convert the result,
// into the temp folder: to try that step on a file without touching a project.
api.MapGet("/debug/regionconv", (string glb, string body, string skeleton, GameData game) =>
{
    var dir = Path.Combine(Path.GetTempPath(), "bg3mm_regionconv");
    Directory.CreateDirectory(dir);
    var marked = Path.Combine(dir, "regions.glb");
    var outGr2 = Path.Combine(dir, "out.GR2");
    try
    {
        var n = ModelConverter.PaintBodyRegions(glb, File.Exists(body) ? body : game.GetBodyGlb(body), marked, name => name.StartsWith("Body", StringComparison.OrdinalIgnoreCase));
        ModelConverter.GlbToGr2(n > 0 ? marked : glb, outGr2, skeleton);
        var root = LSLib.Granny.GR2Utils.LoadModel(outGr2);
        return Results.Ok(new
        {
            marked = n,
            meshes = root.Meshes.Select(m => new { m.Name, verts = m.PrimaryVertexData.Vertices.Count, shapes = m.MorphTargets?.Count ?? 0,
                shapeSizes = m.MorphTargets?.Select(t => t.VertexData.Vertices.Count).Distinct() })
        });
    }
    catch (Exception e) { return Results.Ok(new { error = e.ToString() }); }
});

// Search every .lsf/.lsx inside a package on disk (a save, a pak) for nodes with an attribute whose name or value contains `has`.
api.MapGet("/debug/pakfind", (string path, string has, string? file, int? max, int? depth) =>
{
    using var package = new LSLib.LS.PackageReader().Read(path);
    var hits = new List<object>();
    var files = new List<object>();
    object Dump(LSLib.LS.Node n, int d) => new
    {
        n.Name,
        attributes = n.Attributes.ToDictionary(a => a.Key, a => a.Value.Value is System.Collections.IEnumerable e && a.Value.Value is not string ? "[" + string.Join(", ", e.Cast<object>()) + "]" : a.Value.Value?.ToString()),
        children = d <= 0 ? null : n.Children.SelectMany(c => c.Value).Take(40).Select(c => Dump(c, d - 1))
    };
    foreach (var f in package.Files)
    {
        files.Add(new { f.Name, size = f.Size() });
        var ext = Path.GetExtension(f.Name).ToLowerInvariant();
        if (ext is not (".lsf" or ".lsx")) continue;
        if (file != null && !f.Name.Contains(file, StringComparison.OrdinalIgnoreCase)) continue;
        try
        {
            using var src = f.CreateContentReader();
            using var ms = new MemoryStream();
            src.CopyTo(ms);
            ms.Position = 0;
            var res = LSLib.LS.ResourceUtils.LoadResource(ms, ext == ".lsf" ? LSLib.LS.Enums.ResourceFormat.LSF : LSLib.LS.Enums.ResourceFormat.LSX,
                LSLib.LS.ResourceLoadParameters.FromGameVersion(LSLib.LS.Enums.Game.BaldursGate3));
            void Walk(LSLib.LS.Node n, string where)
            {
                if (hits.Count >= (max ?? 30)) return;
                if (n.Attributes.Any(a => a.Key.Contains(has, StringComparison.OrdinalIgnoreCase) || (a.Value.Value?.ToString() ?? "").Contains(has, StringComparison.OrdinalIgnoreCase)))
                    hits.Add(new { file = f.Name, where, node = Dump(n, depth ?? 1) });
                foreach (var c in n.Children.SelectMany(c => c.Value)) Walk(c, where + "/" + c.Name);
            }
            foreach (var region in res.Regions) Walk(region.Value, region.Key);
        }
        catch (Exception e) { hits.Add(new { file = f.Name, error = e.Message }); }
    }
    return new { files, hits };
});

// Developer aid: one .lsf of a package on disk (a save, a pak) written out as readable .lsx.
api.MapGet("/debug/pak-extract", (string path, string file, string to) =>
{
    using var package = new LSLib.LS.PackageReader().Read(path);
    var f = package.Files.First(x => x.Name.Equals(file, StringComparison.OrdinalIgnoreCase));
    using var src = f.CreateContentReader();
    using var ms = new MemoryStream();
    src.CopyTo(ms);
    ms.Position = 0;
    var load = LSLib.LS.ResourceLoadParameters.FromGameVersion(LSLib.LS.Enums.Game.BaldursGate3);
    var res = LSLib.LS.ResourceUtils.LoadResource(ms, LSLib.LS.Enums.ResourceFormat.LSF, load);
    LSLib.LS.ResourceUtils.SaveResource(res, to, LSLib.LS.Enums.ResourceFormat.LSX, LSLib.LS.ResourceConversionParameters.FromGameVersion(LSLib.LS.Enums.Game.BaldursGate3));
    return new { to, size = new FileInfo(to).Length };
});

// A race body's private part as converted onto the game's swinging bones, as a model the viewer can load.
static SwingPreview? SwingOf(ModProject p, ModItem body, ProjectStore store, BlenderBridge bridge, GameData game)
{
    try
    {
        if (body.Fits.Count == 0) return null;
        var (prefix, fit) = body.Fits.OrderByDescending(x => x.Value.ReceivedAt).First();
        var work = bridge.WorkDir(p, body, prefix);
        var part = BlenderBridge.PrivatePartPath(work);
        var race = p.Races.FirstOrDefault(r => r.Id == body.RaceId);
        if (race?.AllowPrivateParts != true || fit.BodyKey == null || bridge.PrivateRigOf(work) == null || !File.Exists(part)) return null;
        var rig = game.PrivateRig(fit.BodyKey, race.BaseRaceId);
        if (rig == null) return null;
        var glb = Path.Combine(work, "converted", "private_preview.glb");
        if (!File.Exists(glb) || File.GetLastWriteTimeUtc(glb) < File.GetLastWriteTimeUtc(part)) ModelConverter.Gr2ToPreviewGlb(part, glb);
        var rel = Path.GetRelativePath(store.ProjectDir(p), glb).Replace('\\', '/');
        return new SwingPreview
        {
            Url = $"/api/projects/{p.Id}/files/{rel}?t={File.GetLastWriteTimeUtc(glb).Ticks}",
            Bones = rig.SpringBones,
            Settings = body.PrivateSwing
        };
    }
    catch (Exception e)
    {
        Console.Error.WriteLine($"The swinging private part could not be prepared for the preview: {e.Message}");
        return null;
    }
}

// Where the time went since the last reset (a build resets it; ?reset=true does too).
api.MapGet("/debug/prof", (bool? reset) =>
{
    var report = Prof.Report();
    if (reset == true) Prof.Reset();
    return report;
});

// Every bone of a skeleton file (a file on disk or a game path): parent, world position, scale, and whether any number is not finite.
api.MapGet("/debug/bones", (string path, GameData game) =>
{
    var local = File.Exists(path) ? path : game.LocalGameFile(path)!;
    var root = LSLib.Granny.GR2Utils.LoadModel(local);
    return (root.Skeletons ?? new()).Select(sk =>
    {
        var bones = sk.Bones;
        foreach (var b in bones) b.UpdateWorldTransform(bones);
        return new
        {
            skeleton = sk.Name,
            bones = bones.Select(b =>
            {
                var w = b.WorldTransform;
                var t = b.Transform;
                var numbers = new[] { w.M11, w.M12, w.M13, w.M21, w.M22, w.M23, w.M31, w.M32, w.M33, w.M41, w.M42, w.M43 };
                var det = w.M11 * (w.M22 * w.M33 - w.M23 * w.M32) - w.M12 * (w.M21 * w.M33 - w.M23 * w.M31) + w.M13 * (w.M21 * w.M32 - w.M22 * w.M31);
                return new
                {
                    name = b.Name,
                    parent = b.ParentIndex >= 0 ? bones[b.ParentIndex].Name : null,
                    world = new[] { w.M41, w.M42, w.M43 },
                    det,
                    quat = new[] { t.Rotation.X, t.Rotation.Y, t.Rotation.Z, t.Rotation.W },
                    flags = t.Flags,
                    bad = numbers.Any(n => float.IsNaN(n) || float.IsInfinity(n)),
                    // how far the stored inverse bind matrix is from the inverse of the world matrix worked out from the locals
                    inverseError = b.InverseWorldTransform == null || b.InverseWorldTransform.Length != 16 ? -1f : InvErr(w, b.InverseWorldTransform),
                    inverseBad = b.InverseWorldTransform == null || b.InverseWorldTransform.Any(n => float.IsNaN(n) || float.IsInfinity(n)),
                    lod = b.LODError,
                };
            })
        };
    });
});

// A game .lsf/.lsx file as a tree: how often each node name and each attribute value of `count` occurs, and the
// nodes (with their children, `depth` levels) that have an attribute whose name or value contains `has`.
api.MapGet("/debug/lsf", (string path, string? has, string? count, int? depth, int? max, GameData game) =>
{
    var res = File.Exists(path) ? LSLib.LS.ResourceUtils.LoadResource(path, LSLib.LS.ResourceLoadParameters.FromGameVersion(LSLib.LS.Enums.Game.BaldursGate3)) : game.Files.LoadResource(path);
    var names = new Dictionary<string, int>();
    var values = new Dictionary<string, int>();
    var hits = new List<object>();
    object Dump(LSLib.LS.Node n, int d) => new
    {
        n.Name,
        attributes = n.Attributes.ToDictionary(a => a.Key, a => a.Value.Value is System.Collections.IEnumerable e && a.Value.Value is not string ? "[" + string.Join(", ", e.Cast<object>()) + "]" : a.Value.Value?.ToString()),
        children = d <= 0 ? null : n.Children.SelectMany(c => c.Value).Take(60).Select(c => Dump(c, d - 1))
    };
    void Walk(LSLib.LS.Node n)
    {
        names[n.Name] = names.GetValueOrDefault(n.Name) + 1;
        if (count != null && n.Attributes.TryGetValue(count, out var cv)) { var k = cv.Value?.ToString() ?? ""; values[k] = values.GetValueOrDefault(k) + 1; }
        if (has != null && hits.Count < (max ?? 20) &&
            (n.Name.Contains(has, StringComparison.OrdinalIgnoreCase) ||
             n.Attributes.Any(a => a.Key.Contains(has, StringComparison.OrdinalIgnoreCase) || (a.Value.Value?.ToString() ?? "").Contains(has, StringComparison.OrdinalIgnoreCase))))
            hits.Add(Dump(n, depth ?? 2));
        foreach (var c in n.Children.SelectMany(c => c.Value)) Walk(c);
    }
    foreach (var region in res.Regions.Values) Walk(region);
    return new { names = names.OrderByDescending(k => k.Value).Take(150), values = values.OrderByDescending(k => k.Value).Take(150), hits };
});

// Shape keys (morph targets) and the bones that drive them, in the game's model files whose path contains q.
api.MapGet("/debug/morphs", (string q, int? max, GameData game) =>
    game.Files.Find(p => p.EndsWith(".gr2", StringComparison.OrdinalIgnoreCase) && p.Contains(q, StringComparison.OrdinalIgnoreCase)).Take(max ?? 12).Select(p =>
    {
        try
        {
            var root = LSLib.Granny.GR2Utils.LoadModel(game.LocalGameFile(p)!);
            var bones = root.Skeletons?.FirstOrDefault()?.Bones;
            var baseIndex = bones?.FindIndex(b => b.Name.Equals("blendshape_base", StringComparison.OrdinalIgnoreCase)) ?? -1;
            return (object)new
            {
                path = p,
                meshes = (root.Meshes ?? new()).Select(m => new
                {
                    m.Name,
                    vertices = m.PrimaryVertexData.Vertices.Count,
                    morphs = m.MorphTargets?.Count ?? 0,
                    names = m.MorphTargets?.Take(80).Select(t => t.ScalarName),
                    deltaVertices = m.MorphTargets?.Take(6).Select(t => t.VertexData?.Vertices?.Count ?? 0),
                    annotations = m.MorphTargets?.FirstOrDefault()?.VertexData?.VertexAnnotationSets?.Select(a => a.Name)
                }),
                bones = bones?.Count,
                special = bones?.Where(b => b.Name.Contains("blendshape", StringComparison.OrdinalIgnoreCase) || b.Name.Contains("wrinkle", StringComparison.OrdinalIgnoreCase)).Select(b => b.Name),
                drivers = baseIndex < 0 ? null : bones!.Where(b => b.ParentIndex == baseIndex).Select(b => b.Name).Take(120)
            };
        }
        catch (Exception e) { return new { path = p, error = e.Message }; }
    }));

// For the shape-key tester in the 3D preview: what the game's drivers are made of on a model with these
// shape keys, and the game's own face poses to try them with.
api.MapPost("/shapekeys/test", (List<string> names, string? rig, string? body, GameData game) =>
{
    var chosen = string.IsNullOrEmpty(rig) ? game.FaceRigFor(body) : rig;
    return new
    {
        drivers = ShapeDrivers.Resolve(names),
        rig = chosen,
        rigs = game.FaceRigs(),
        expressions = game.FaceExpressions(chosen)
    };
});
// Reads a game model file back as a preview model, the way the preview does; says why when it fails.
api.MapGet("/debug/gr2glb", (string path) =>
{
    var glb = Path.Combine(Path.GetTempPath(), "bg3mm_gr2glb.glb");
    var notes = new List<string>();
    try { ModelConverter.Gr2ToGlb(path, glb); notes.Add("plain: ok " + new FileInfo(glb).Length); }
    catch (Exception e) { notes.Add("plain: " + e); }
    try { ModelConverter.Gr2ToPreviewGlb(path, glb); notes.Add("merged: ok " + new FileInfo(glb).Length); }
    catch (Exception e) { notes.Add("merged: " + e); }
    return notes;
});
api.MapGet("/debug/shapekeys", (string path) => ModelConverter.ShapeKeyDetails(path));
// Which side of the model each shape key moves: vertices moved with x above and below zero, and the largest move on each side.
api.MapGet("/debug/shapesides", (string path, string? has) =>
{
    var root = LSLib.Granny.GR2Utils.LoadModel(path);
    return (root.Meshes ?? new()).Where(m => m.MorphTargets is { Count: > 0 }).Select(m =>
    {
        var verts = m.PrimaryVertexData.Vertices;
        return new
        {
            mesh = m.Name,
            plus = verts.Count(v => v.Position.X > 0.0005f), minus = verts.Count(v => v.Position.X < -0.0005f),
            shapes = m.MorphTargets.Where(t => has == null || t.ScalarName.Contains(has, StringComparison.OrdinalIgnoreCase)).Select(t =>
            {
                var d = t.VertexData.Vertices;
                var map = t.VertexData.VertexAnnotationSets?.FirstOrDefault(a => a.Name == "BlendShapeIndexMapping")?.VertexAnnotations as List<ushort>;
                int plus = 0, minus = 0; float maxPlus = 0, maxMinus = 0;
                for (var i = 0; map != null && i < verts.Count && i < map.Count; i++)
                {
                    var len = map[i] < d.Count ? d[map[i]].Position.Length : 0;
                    if (len < 1e-5f) continue;
                    if (verts[i].Position.X > 0) { plus++; maxPlus = Math.Max(maxPlus, len); } else { minus++; maxMinus = Math.Max(maxMinus, len); }
                }
                return new { name = t.ScalarName, plus, minus, maxPlus, maxMinus };
            })
        };
    });
});
// Poses a head part's eyelid bones as a game face pose has them and compares where that carries the
// eyelid vertices with where the blink shape keys would move them.
api.MapGet("/debug/lidcheck", (string head, string pose, GameData game) =>
{
    var root = LSLib.Granny.GR2Utils.LoadModel(head);
    var bones = root.Skeletons[0].Bones;
    var anim = LSLib.Granny.GR2Utils.LoadModel(File.Exists(pose) ? pose : game.LocalGameFile(game.Files.Find(f => f.EndsWith("/" + pose, StringComparison.OrdinalIgnoreCase)).First())!);
    OpenTK.Mathematics.Matrix4 World(int i, Dictionary<int, OpenTK.Mathematics.Matrix4>? posed)
    {
        var w = OpenTK.Mathematics.Matrix4.Identity;
        for (var k = i; k >= 0; k = bones[k].ParentIndex) w *= posed != null && posed.TryGetValue(k, out var m) ? m : bones[k].Transform.ToMatrix4Composite();
        return w;
    }
    var posedLocal = new Dictionary<int, OpenTK.Mathematics.Matrix4>();
    foreach (var t in (anim.TrackGroups ?? new()).SelectMany(g => g.TransformTracks ?? new()))
    {
        var i = bones.FindIndex(b => b.Name == t.Name);
        if (i < 0 || !t.Name.Contains("lid")) continue;
        if (t.OrientationCurve?.CurveData is not LSLib.Granny.Model.CurveData.D4Constant32f q) continue;
        var tr = new LSLib.Granny.GR2.Transform();
        tr.SetTranslation(t.PositionCurve?.CurveData is LSLib.Granny.Model.CurveData.D3Constant32f c ? new OpenTK.Mathematics.Vector3(c.Controls[0], c.Controls[1], c.Controls[2]) : bones[i].Transform.Translation);
        tr.SetRotation(new OpenTK.Mathematics.Quaternion(q.Controls[0], q.Controls[1], q.Controls[2], q.Controls[3]));
        posedLocal[i] = tr.ToMatrix4Composite();
    }
    return (root.Meshes ?? new()).Select(m =>
    {
        var verts = m.PrimaryVertexData.Vertices;
        var motion = (m.BoneBindings ?? new()).Select(b =>
        {
            var i = bones.FindIndex(x => x.Name == b.BoneName);
            return i < 0 ? OpenTK.Mathematics.Matrix4.Identity : World(i, null).Inverted() * World(i, posedLocal);
        }).ToList();
        var want = new OpenTK.Mathematics.Vector3[verts.Count];
        foreach (var shape in new[] { "head_blendshape.blink_l_bs", "head_blendshape.blink_r_bs" })
        {
            var t = m.MorphTargets?.FirstOrDefault(x => x.ScalarName == shape);
            var map = t?.VertexData.VertexAnnotationSets?.FirstOrDefault(a => a.Name == "BlendShapeIndexMapping")?.VertexAnnotations as List<ushort>;
            var len = (t?.VertexData.VertexAnnotationSets?.FirstOrDefault(a => a.Name == "MaxVertDisplacement")?.VertexAnnotations as List<float>)?.FirstOrDefault() ?? 0;
            if (t == null || map == null) continue;
            for (var i = 0; i < verts.Count && i < map.Count; i++) if (map[i] < t.VertexData.Vertices.Count) want[i] += t.VertexData.Vertices[map[i]].Position * len;
        }
        int moved = 0, onLid = 0; float sumWant = 0, sumError = 0, maxError = 0, maxWant = 0, maxGot = 0;
        for (var i = 0; i < verts.Count; i++)
        {
            var v = verts[i];
            var got = OpenTK.Mathematics.Vector3.Zero;
            var lid = false;
            if (v.Format.HasBoneWeights)
                for (var k = 0; k < 4; k++)
                {
                    if (v.BoneWeights[k] == 0) continue;
                    got += (OpenTK.Mathematics.Vector3.TransformPosition(v.Position, motion[v.BoneIndices[k]]) - v.Position) * (v.BoneWeights[k] / 255f);
                    lid |= m.BoneBindings[v.BoneIndices[k]].BoneName.Contains("lid");
                }
            if (lid) onLid++;
            if (want[i].Length < 2e-5f && got.Length < 2e-5f) continue;
            moved++;
            var e = (got - want[i]).Length;
            sumWant += want[i].Length; sumError += e; maxError = Math.Max(maxError, e); maxWant = Math.Max(maxWant, want[i].Length); maxGot = Math.Max(maxGot, got.Length);
        }
        return new { mesh = m.Name, skinned = verts[0].Format.HasBoneWeights, bones = m.BoneBindings?.Select(b => b.BoneName), verticesOnLids = onLid, moved,
            meanWanted = moved > 0 ? sumWant / moved : 0, meanError = moved > 0 ? sumError / moved : 0, maxWanted = maxWant, maxGot, maxError };
    });
});
// The weight the game would give each blink driver of a head skeleton in a game face pose: the driver
// bone's position in blendshape_base's frame, X, 1 cm = 1 (as the game computes it).
api.MapGet("/debug/driverweight", (string skeleton, string pose, GameData game) =>
{
    var bones = LSLib.Granny.GR2Utils.LoadModel(skeleton).Skeletons[0].Bones;
    var anim = LSLib.Granny.GR2Utils.LoadModel(File.Exists(pose) ? pose : game.LocalGameFile(game.Files.Find(f => f.EndsWith("/" + pose, StringComparison.OrdinalIgnoreCase)).First())!);
    var posed = new Dictionary<int, OpenTK.Mathematics.Matrix4>();
    foreach (var t in (anim.TrackGroups ?? new()).SelectMany(g => g.TransformTracks ?? new()))
    {
        var i = bones.FindIndex(b => b.Name == t.Name);
        if (i < 0 || t.OrientationCurve?.CurveData is not LSLib.Granny.Model.CurveData.D4Constant32f q) continue;
        var tr = new LSLib.Granny.GR2.Transform();
        tr.SetTranslation(t.PositionCurve?.CurveData is LSLib.Granny.Model.CurveData.D3Constant32f c ? new OpenTK.Mathematics.Vector3(c.Controls[0], c.Controls[1], c.Controls[2]) : bones[i].Transform.Translation);
        tr.SetRotation(new OpenTK.Mathematics.Quaternion(q.Controls[0], q.Controls[1], q.Controls[2], q.Controls[3]));
        posed[i] = tr.ToMatrix4Composite();
    }
    OpenTK.Mathematics.Matrix4 World(int i, bool inPose)
    {
        var w = OpenTK.Mathematics.Matrix4.Identity;
        for (var k = i; k >= 0; k = bones[k].ParentIndex) w *= inPose && posed.TryGetValue(k, out var m) ? m : bones[k].Transform.ToMatrix4Composite();
        return w;
    }
    var b = bones.FindIndex(x => x.Name == "blendshape_base");
    float Weight(int i, bool inPose) => OpenTK.Mathematics.Vector3.TransformPosition(World(i, inPose).Row3.Xyz, World(b, inPose).Inverted()).X * 100f;
    return bones.Select((bone, i) => (bone, i)).Where(x => x.bone.Name.StartsWith("blink") || x.bone.Name is "squint_l_bs_driver" or "jaw_open_bs_driver")
        .Select(x => new { driver = x.bone.Name, parent = bones[x.bone.ParentIndex].Name, rest = Weight(x.i, false), posed = Weight(x.i, true) });
});
// Over a set of game face animations: how far the upper eyelid turns towards "closed" (degrees, measured
// against the sleeping pose's turn; negative = lid raised), and how strongly each shape driver is used.
api.MapGet("/debug/animstats", (string q, string skeleton, string closedPose, GameData game) =>
{
    string Local(string f) => game.LocalGameFile(f)!;
    var rest = LSLib.Granny.GR2Utils.LoadModel(Local(skeleton)).Skeletons[0].Bones.ToDictionary(b => b.Name, b => b.Transform);
    OpenTK.Mathematics.Quaternion Closed(string bone)
    {
        var t = LSLib.Granny.GR2Utils.LoadModel(Local(game.Files.Find(f => f.EndsWith("/" + closedPose, StringComparison.OrdinalIgnoreCase)).First()))
            .TrackGroups.SelectMany(g => g.TransformTracks).First(x => x.Name == bone);
        var c = ((LSLib.Granny.Model.CurveData.D4Constant32f)t.OrientationCurve.CurveData).Controls;
        return new OpenTK.Mathematics.Quaternion(c[0], c[1], c[2], c[3]);
    }
    const string lid = "eye_l_upperlid_02";
    var restTurn = rest[lid].Rotation;
    var closedRel = Closed(lid) * OpenTK.Mathematics.Quaternion.Invert(restTurn);
    closedRel.ToAxisAngle(out var closedAxis, out float closedAngle);
    var drivers = new Dictionary<string, List<float>>();
    var files = game.Files.Find(f => f.Contains(q, StringComparison.OrdinalIgnoreCase) && f.EndsWith(".gr2", StringComparison.OrdinalIgnoreCase)).Take(80).ToList();
    var rows = new List<object>();
    foreach (var file in files)
    {
        try
        {
            var anim = LSLib.Granny.GR2Utils.LoadModel(Local(file));
            var angles = new List<float>();
            foreach (var t in (anim.TrackGroups ?? new()).SelectMany(g => g.TransformTracks ?? new()))
            {
                if (t.Name == lid && t.OrientationCurve?.CurveData is { } oc)
                    foreach (var quat in oc.GetQuaternions())
                    {
                        var rel = quat * OpenTK.Mathematics.Quaternion.Invert(restTurn);
                        if (rel.W < 0) rel = new OpenTK.Mathematics.Quaternion(-rel.Xyz, -rel.W);
                        rel.ToAxisAngle(out var axis, out float angle);
                        angles.Add(OpenTK.Mathematics.MathHelper.RadiansToDegrees(angle) * OpenTK.Mathematics.Vector3.Dot(axis, closedAxis));
                    }
                if (t.Name.EndsWith("_bs_driver") && t.PositionCurve?.CurveData is { } pc)
                {
                    if (!drivers.TryGetValue(t.Name, out var list)) drivers[t.Name] = list = new();
                    list.AddRange(pc.GetPoints().Select(v => v.X * 100f));
                }
            }
            if (angles.Count > 0)
                rows.Add(new { file = file.Split('/').Last(), samples = angles.Count, min = angles.Min(), mean = angles.Average(), max = angles.Max() });
        }
        catch (Exception e) { rows.Add(new { file = file.Split('/').Last(), error = e.Message }); }
    }
    return new
    {
        closedDegrees = OpenTK.Mathematics.MathHelper.RadiansToDegrees(closedAngle),
        files = rows,
        drivers = drivers.OrderBy(d => d.Key).Select(d => new { driver = d.Key, mean = d.Value.Average(), p90 = d.Value.OrderBy(x => x).ElementAt((int)(d.Value.Count * 0.9)), max = d.Value.Max(), min = d.Value.Min() })
    };
});
api.MapGet("/debug/clothslots", (GameData game) => game.ClothSlots());
// Experiment: write a shading frame into every shape key of a copy of a file, and read it back.
api.MapGet("/debug/frametest", (string path, string n, string t, string b) =>
    ModelConverter.FrameTest(path, n, t, b));
// The shading frames a game file's shape keys store (to see what "no change" looks like there).
api.MapGet("/debug/morphframes", (string path, int? shape, GameData game) =>
{
    var local = File.Exists(path) ? path : game.LocalGameFile(path)!;
    var root = LSLib.Granny.GR2Utils.LoadModel(local);
    return (root.Meshes ?? new()).Where(m => m.MorphTargets is { Count: > 0 }).Take(2).Select(m =>
    {
        var t = m.MorphTargets[Math.Min(shape ?? 0, m.MorphTargets.Count - 1)];
        var v = t.VertexData.Vertices;
        float[] F(OpenTK.Mathematics.Vector3 a) => new[] { a.X, a.Y, a.Z };
        var order = Enumerable.Range(0, v.Count).OrderByDescending(i => v[i].Position.Length).ToList();
        var picks = new[] { 0 }.Concat(order.Take(5)).Concat(order.Skip(order.Count / 2).Take(3)).Concat(order.TakeLast(3)).Distinct();
        return new
        {
            mesh = m.Name, shape = t.ScalarName, deltas = v.Count,
            identityFrames = v.Count(x => (x.Tangent - new OpenTK.Mathematics.Vector3(1, 0, 0)).Length < 0.02f && (x.Binormal - new OpenTK.Mathematics.Vector3(0, 1, 0)).Length < 0.02f),
            nearIdentity = v.Count(x => (x.Tangent - new OpenTK.Mathematics.Vector3(1, 0, 0)).Length < 0.3f && (x.Binormal - new OpenTK.Mathematics.Vector3(0, 1, 0)).Length < 0.3f),
            samples = picks.Select(i => new { i, move = F(v[i].Position), normal = F(v[i].Normal), tangent = F(v[i].Tangent), binormal = F(v[i].Binormal) })
        };
    });
});
// A copy of a head file with test shape keys: shapes = name:where:radius:push, comma separated (where = nose, top or chin).
api.MapGet("/debug/shapekeytest", (string src, string dst, string mesh, string shapes) =>
    ModelConverter.WriteTestShapeKeys(src, dst, mesh, shapes.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(s =>
    {
        var p = s.Split(':');
        return (p[0], p[1], float.Parse(p[2], System.Globalization.CultureInfo.InvariantCulture), float.Parse(p[3], System.Globalization.CultureInfo.InvariantCulture));
    })));

api.MapGet("/debug/materialtemplates", (GameData game) => game.MaterialTemplates.Select(t => new
{
    shader = t.Key,
    name = t.Value.Str("Name"),
    vertexMask = t.Value.Kids("Texture2DParameters").Any(p => p.Str("ParameterName") == "VertexColor_MSK"),
    textures = t.Value.Kids("Texture2DParameters").Select(p => p.Str("ParameterName") + (p.Str("Enabled") == "True" ? "*" : ""))
}));

api.MapGet("/debug/gr2", (string path) =>
{
    var root = LSLib.Granny.GR2Utils.LoadModel(path);
    static bool Bad(OpenTK.Mathematics.Vector3 v) => float.IsNaN(v.X) || float.IsNaN(v.Y) || float.IsNaN(v.Z) || float.IsInfinity(v.X + v.Y + v.Z);
    return (root.Meshes ?? new()).Select(m =>
    {
        var verts = m.PrimaryVertexData.Vertices;
        var idx = m.PrimaryTopology.Indices ?? m.PrimaryTopology.Indices16?.Select(i => (int)i).ToList() ?? new List<int>();
        return new
        {
            m.Name,
            vertices = verts.Count,
            indices = idx.Count,
            maxIndex = idx.Count > 0 ? idx.Max() : -1,
            outOfRange = idx.Count(i => i >= verts.Count),
            firstBad = idx.FindIndex(i => i >= verts.Count),
            badNormals = verts.Count(v => Bad(v.Normal)),
            badTangents = verts.Count(v => Bad(v.Tangent)),
            zeroTangents = verts.Count(v => v.Tangent.Length < 1e-6f),
            badPositions = verts.Count(v => Bad(v.Position)),
            format = m.VertexFormat?.ToString(),
            flags = m.ExtendedData?.UserMeshProperties?.Flags,
            layout = string.Join(" ", m.ExtendedData?.UserMeshProperties?.FormatDescs?.Select(d => $"{(LSLib.Granny.Model.DivinityVertexUsage)d.Usage[0]}{d.UsageIndex[0]}:{d.Format[0]}x{d.Size[0]}") ?? Array.Empty<string>()),
            layoutMatches = m.ExtendedData?.UserMeshProperties?.FormatDescs == null ? (bool?)null
                : LSLib.Granny.Model.DivinityFormatDesc.FromVertexFormat(m.PrimaryVertexData.Vertices[0].Format)
                    .Select(d => (d.Usage[0], d.UsageIndex[0], d.Format[0], d.Size[0]))
                    .SequenceEqual(m.ExtendedData.UserMeshProperties.FormatDescs.Select(d => (d.Usage[0], d.UsageIndex[0], d.Format[0], d.Size[0]))),
            meshFlags = m.ExtendedData?.UserMeshProperties?.MeshFlags.ToString(),
            clothFlags = m.ExtendedData?.UserMeshProperties?.ClothFlags.ToString(),
            ext = m.ExtendedData == null ? null : new { m.ExtendedData.MeshProxy, m.ExtendedData.Rigid, m.ExtendedData.Cloth, m.ExtendedData.Spring, m.ExtendedData.Occluder, m.ExtendedData.LOD, m.ExtendedData.UserDefinedProperties },
            lod = m.ExtendedData?.UserMeshProperties?.Lod,
            lodDistance = m.ExtendedData?.UserMeshProperties?.LodDistance,
            order = m.ExportOrder,
            bones = m.BoneBindings?.Select(b => b.BoneName),
            colors = new[] { 0, 1, 2, 3 }.Select(c => string.Join(" ", verts.GroupBy(v => (int)Math.Round(v.Color0[c] * 255)).OrderByDescending(g => g.Count()).Take(24).Select(g => $"{g.Key}:{g.Count()}"))),
            // Triangles whose corners carry different area marks: the game stretches these into spikes.
            mixedTriangles = Enumerable.Range(0, idx.Count / 3).Count(t =>
            {
                int G(int i) => (int)Math.Round(verts[idx[t * 3 + i]].Color0.Y * 255);
                return G(0) != G(1) || G(1) != G(2);
            }),
            bindings = m.BoneBindings?.Count ?? 0,
            emptyObbs = m.BoneBindings?.Count(b => b.OBBMin == null || b.OBBMax == null || b.OBBMin.Zip(b.OBBMax).All(p => Math.Abs(p.First - p.Second) < 1e-6f)) ?? 0,
            sampleObbs = m.BoneBindings?.Where(b => b.BoneName is "Head_M" or "Chest_M" or "Hip_L").Select(b => new { b.BoneName, b.OBBMin, b.OBBMax }),
            groups = m.PrimaryTopology.Groups?.Select(g => new { g.TriFirst, g.TriCount, g.MaterialIndex })
        };
    });
});

// Every vertex of one mesh of a GR2 file: position, colour (0-255) and the triangle list.
// The cloth mapping this app would write for a mesh file, unpacked, to compare with the game's own.
api.MapGet("/debug/clothlinks", (string path) => ModelConverter.ClothLinks(path).Select(l =>
{
    using var z = new System.IO.Compression.ZLibStream(new MemoryStream(l.Closest), System.IO.Compression.CompressionMode.Decompress);
    using var raw = new MemoryStream();
    z.CopyTo(raw);
    return new { physics = l.Physics, visible = l.Visible, count = l.Count, hex = Convert.ToHexString(raw.ToArray()) };
}));
// Every shader the game's materials use that has all of the named texture parameters (comma separated), with an example material.
api.MapGet("/debug/shaders", (string has, GameData game) =>
{
    var need = has.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    var found = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
    foreach (var path in game.Files.Find(p => p.EndsWith("/_merged.lsf", StringComparison.OrdinalIgnoreCase) && p.Contains("/Content/")))
    {
        LSLib.LS.Resource res;
        try { res = game.Files.LoadResource(path); } catch { continue; }
        if (!res.Regions.TryGetValue("MaterialBank", out var bank)) continue;
        foreach (var mat in bank.Kids("Resource"))
        {
            var shader = mat.Str("SourceFile") ?? "";
            if (found.ContainsKey(shader)) continue;
            var names = mat.Kids("Texture2DParameters").Select(t => t.Str("ParameterName") ?? "").ToList();
            if (!need.All(n => names.Any(x => x.Contains(n, StringComparison.OrdinalIgnoreCase)))) continue;
            found[shader] = new { example = mat.Str("Name"), id = mat.Str("ID"), file = path, textures = names,
                virtualTextures = mat.Kids("VirtualTextureParameters").Select(t => t.Str("ParameterName")).ToList() };
        }
    }
    return found;
});
api.MapGet("/debug/privaterig", (string body, string? race, GameData game) => game.PrivateRig(body, race));
api.MapGet("/debug/gr2verts", (string path, string mesh) =>
{
    var root = LSLib.Granny.GR2Utils.LoadModel(path);
    var m = root.Meshes.First(x => x.Name == mesh);
    var verts = m.PrimaryVertexData.Vertices;
    return new
    {
        positions = verts.Select(v => new[] { v.Position.X, v.Position.Y, v.Position.Z }),
        normals = verts.Select(v => new[] { v.Normal.X, v.Normal.Y, v.Normal.Z }),
        tangents = verts.Select(v => new[] { v.Tangent.X, v.Tangent.Y, v.Tangent.Z }),
        binormals = verts.Select(v => new[] { v.Binormal.X, v.Binormal.Y, v.Binormal.Z }),
        uvs = verts.Select(v => new[] { v.TextureCoordinates0.X, v.TextureCoordinates0.Y }),
        weights = verts.Select(v => new[] { v.BoneIndices.A, v.BoneIndices.B, v.BoneIndices.C, v.BoneIndices.D, v.BoneWeights.A, v.BoneWeights.B, v.BoneWeights.C, v.BoneWeights.D }),
        colors = verts.Select(v => new[] { (int)Math.Round(v.Color0.X * 255), (int)Math.Round(v.Color0.Y * 255), (int)Math.Round(v.Color0.Z * 255), (int)Math.Round(v.Color0.W * 255) }),
        indices = m.PrimaryTopology.Indices ?? m.PrimaryTopology.Indices16?.Select(i => (int)i).ToList()
    };
});

api.MapGet("/debug/files", (string q, GameData game) =>
    game.Files.Find(p => p.Contains(q, StringComparison.OrdinalIgnoreCase)).Take(60));

// Try converting part of an exported GLB onto some other game skeleton (for experiments).
api.MapGet("/debug/partconv", (string glb, string skeleton, string prefix, GameData game) =>
{
    var skel = Path.Combine(SettingsStore.CacheDir, "game", skeleton.Replace('/', Path.DirectorySeparatorChar));
    if (!File.Exists(skel)) game.Files.ExtractTo(skeleton, skel);
    var dir = Path.Combine(Path.GetTempPath(), "bg3mm_partconv");
    Directory.CreateDirectory(dir);
    var sub = Path.Combine(dir, "sub.glb");
    var outGr2 = Path.Combine(dir, "sub.GR2");
    try
    {
        var kept = ModelConverter.KeepMeshes(glb, sub, n => n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        ModelConverter.GlbToGr2(sub, outGr2, skel);
        var root = LSLib.Granny.GR2Utils.LoadModel(outGr2);
        return Results.Ok(new
        {
            kept,
            meshes = root.Meshes.Select(m => new { m.Name, verts = m.PrimaryVertexData.Vertices.Count, bones = m.BoneBindings?.Select(b => b.BoneName) }),
            skeletonBones = root.Skeletons?.FirstOrDefault()?.Bones.Count
        });
    }
    catch (Exception e)
    {
        return Results.Ok(new { error = e.ToString() });
    }
});

api.MapGet("/debug/raw", (string path, GameData game) =>
    game.Files.Exists(path) ? Results.File(game.Files.ReadAllBytes(path), "application/octet-stream") : Results.NotFound());

// How an animation stores each bone: curve formats, constant positions, and the skeleton's rest position.
api.MapGet("/debug/anim", (string path, string skeleton, GameData game) =>
{
    string Local(string p)
    {
        var f = Path.Combine(SettingsStore.CacheDir, "game", p.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(f)) game.Files.ExtractTo(p, f);
        return f;
    }
    var anim = LSLib.Granny.GR2Utils.LoadModel(Local(path));
    var skel = LSLib.Granny.GR2Utils.LoadModel(Local(skeleton));
    var rest = skel.Skeletons.SelectMany(s => s.Bones).GroupBy(b => b.Name).ToDictionary(g => g.Key, g => g.First().Transform);
    var rows = new List<object>();
    foreach (var group in anim.TrackGroups ?? new())
    {
        foreach (var t in group.TransformTracks ?? new())
        {
            float[]? constant = t.PositionCurve?.CurveData is LSLib.Granny.Model.CurveData.D3Constant32f c ? c.Controls : null;
            rest.TryGetValue(t.Name, out var r);
            rows.Add(new
            {
                bone = t.Name,
                flags = t.Flags,
                position = t.PositionCurve?.CurveData?.GetType().Name,
                orientation = t.OrientationCurve?.CurveData?.GetType().Name,
                degree = t.OrientationCurve?.CurveData is { } cd
                    ? (cd.GetType().GetFields().FirstOrDefault(f => f.FieldType.Name == "CurveDataHeader")?.GetValue(cd) as LSLib.Granny.Model.CurveData.CurveDataHeader)?.Degree
                    : null,
                knots = t.OrientationCurve?.CurveData?.NumKnots(),
                scale = t.ScaleShearCurve?.CurveData?.GetType().Name,
                constant,
                turn = t.OrientationCurve?.CurveData is LSLib.Granny.Model.CurveData.D4Constant32f q ? q.Controls : null,
                restTurn = r == null ? null : new[] { r.Rotation.X, r.Rotation.Y, r.Rotation.Z, r.Rotation.W },
                rest = r == null ? null : new[] { r.Translation.X, r.Translation.Y, r.Translation.Z }
            });
        }
    }
    return new { tracks = rows.Count, groups = anim.TrackGroups?.Count, rows };
});

// A model's record in the game's bank, attribute by attribute (to compare one model's settings with another's).
api.MapGet("/debug/bank/{file}", (string file, GameData game) =>
{
    var node = game.BankNode(game.VisualIdForFile(file + ".GR2") ?? file);
    if (node == null) return Results.NotFound();
    object Dump(LSLib.LS.Node n, int depth) => new
    {
        n.Name,
        attributes = n.Attributes.ToDictionary(a => a.Key, a => a.Value.Value?.ToString()),
        children = depth > 2 ? null : n.Children.SelectMany(c => c.Value).Take(40).Select(c => Dump(c, depth + 1))
    };
    return Results.Ok(Dump(node, 0));
});
api.MapGet("/debug/look/{file}", (string file, GameData game) =>
{
    var id = game.VisualIdForFile(file + ".GR2") ?? file;
    return game.StockMaterials(id);
});

api.MapGet("/debug/vt", (string gtex, int layer, GameData game) =>
{
    var p = game.VirtualLayer(gtex, layer, 1024);
    if (p == null) return Results.NotFound();
    for (var i = 3; i < p.D.Length; i += 4) p.D[i] = 255;
    return Results.File(GameData.Encode(p, jpeg: false), "image/png");
});

api.MapGet("/debug/textures", (string q, GameData game) =>
    game.Textures.Find(p => p.Contains(q, StringComparison.OrdinalIgnoreCase)).Take(200));

api.MapGet("/debug/texture", (string path, GameData game) =>
{
    var dds = game.Textures.Read(path);
    if (dds == null) return Results.NotFound();
    var png = Path.Combine(Path.GetTempPath(), "bg3mm_debug_" + Guid.NewGuid().ToString("N") + ".png");
    Icons.DdsToPng(dds, png, 1024);
    var bytes = File.ReadAllBytes(png);
    File.Delete(png);
    return Results.File(bytes, "image/png");
});

// Stock bodies an in-game item has its own mesh for, to choose which version to start a fit from.
// What a stock race gives at level 1 and every god, as the starting point for a race's own traits.
api.MapGet("/game/race-traits", (string race, GameData game) =>
{
    var traits = game.BaseRaceTraits(race);
    return new
    {
        traits,
        passives = traits.Passives.Select(game.DescribePassive),
        gods = game.Gods()
    };
});
api.MapGet("/game/passives", (string? q, string? names, GameData game) =>
    !string.IsNullOrEmpty(names)
        ? names.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(game.DescribePassive).ToList()
        : game.FindPassives(q ?? ""));

// The body areas an item can hide, which it hides by default and which are ticked for it now.
api.MapGet("/projects/{id}/items/{itemId}/hidden-areas", (string id, string itemId, ProjectStore store, GameData game, BlenderBridge bridge) =>
{
    var p = RequireProject(store, id);
    var item = RequireItem(p, itemId);
    var bodyKey = bridge.RaceTarget(p, item)?.Body.BodyKey ?? item.FitBody;
    var defaults = game.DefaultHiddenAreas(item, bodyKey);
    return new
    {
        all = game.BodyRegionValues.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase),
        defaults,
        current = item.HiddenAreas ?? defaults,
        custom = item.HiddenAreas != null,
        // Headwear: whether hair stays visible as the game has the item (always hidden for one made here).
        keepHairDefault = item.StockItem != null &&
                          game.StockItemVisualTags(item.StockItem.TemplateId, !string.IsNullOrEmpty(item.SeedBody) ? item.SeedBody : bodyKey ?? "")
                              .Contains(GameData.KeepHairTag, StringComparer.OrdinalIgnoreCase)
    };
});

api.MapGet("/game/item-bodies", (string template, GameData game) =>
    game.StockItemBodies(template).Select(b => new { key = b.Key, label = b.Label }));

api.MapGet("/game/hairs", (string? races, GameData game) =>
    game.StockHairs((races ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)));

// ---- icons

ItemKind ParseKind(string kind) =>
    Enum.TryParse<ItemKind>(kind, ignoreCase: true, out var k) ? k : throw new UserError($"Unknown item type “{kind}”.");

api.MapGet("/game/icons", (string kind, string? q, GameData game) => game.StockIcons(ParseKind(kind), q ?? ""));

api.MapGet("/game/icon/{name}", (string name, GameData game) =>
{
    var png = Icons.StockPng(game.Files, name);
    return png == null ? Results.NotFound() : Results.File(png, "image/png");
});

// The picture the item will actually have in game: its own image, a chosen stock icon, or the base item's.
api.MapGet("/projects/{id}/items/{itemId}/icon", (string id, string itemId, ProjectStore store, GameData game, ModBuilder mods) =>
{
    var p = RequireProject(store, id);
    var item = RequireItem(p, itemId);
    var custom = store.IconPath(p, item);
    if (item.IconMode == "custom" && File.Exists(custom)) return Results.File(custom, "image/png");
    var name = item.IconMode == "stock" && !string.IsNullOrEmpty(item.StockIcon) ? item.StockIcon : mods.BaseIconName(item.Kind);
    var png = name == null ? null : Icons.StockPng(game.Files, name);
    return png == null ? Results.NotFound() : Results.File(png, "image/png");
});

api.MapPost("/projects/{id}/items/{itemId}/icon", (string id, string itemId, IconUpload upload, ProjectStore store) =>
{
    var p = RequireProject(store, id);
    var item = RequireItem(p, itemId);
    var comma = upload.DataUrl.IndexOf(',');
    if (!upload.DataUrl.StartsWith("data:image/") || comma < 0) throw new UserError("Expected an image.");
    byte[] bytes;
    try { bytes = Convert.FromBase64String(upload.DataUrl[(comma + 1)..]); }
    catch (FormatException) { throw new UserError("The image data could not be read."); }
    Icons.SaveCustom(bytes, store.IconPath(p, item));
    item.IconMode = "custom";
    item.IconVersion = DateTime.UtcNow.Ticks;
    store.Save(p);
    return p;
});

// Converted game assets (base bodies, idle animations) for the 3D preview.
api.MapGet("/cache/{**path}", (string path) => Files.Serve(SettingsStore.CacheDir, path));
api.MapGet("/projects/{id}/files/{**path}", (string id, string path, ProjectStore store) =>
    Files.Serve(store.ProjectDir(RequireProject(store, id)), path));

api.MapGet("/projects/{id}/items/{itemId}/preview", (string id, string itemId, ProjectStore store, GameData game, BlenderBridge bridge) =>
{
    var p = RequireProject(store, id);
    var item = RequireItem(p, itemId);
    if (item.Kind == ItemKind.Prop)
    {
        // A weapon, shield or instrument model is shown on its own.
        var prop = new PreviewInfo();
        if (!item.Fits.TryGetValue(BlenderBridge.PropKey, out var propFit) || propFit.GlbPath == null ||
            !File.Exists(Path.Combine(store.ProjectDir(p), propFit.GlbPath)))
        {
            prop.Message = "Make the model in Blender (step 6) and send it back to see it here.";
            return prop;
        }
        string? PropUrl(string? rel) => rel == null ? null : $"/api/projects/{p.Id}/files/{rel.Replace('\\', '/')}?t={propFit.ReceivedAt?.Ticks}";
        prop.OutfitUrl = PropUrl(Files.WebGlb(store.ProjectDir(p), propFit.GlbPath));
        prop.OutfitTextures = propFit.Materials.Select(m => new PreviewTexture
        {
            Mesh = m.Mesh,
            Name = m.Name,
            BaseColorUrl = PropUrl(m.BaseColor),
            NormalUrl = PropUrl(m.Normal),
            MetalRoughUrl = PropUrl(m.MetalRough),
            OcclusionUrl = PropUrl(m.Occlusion),
            EmissiveUrl = PropUrl(m.Emissive),
            BaseColorFactor = m.BaseColorFactor,
            EmissiveFactor = m.EmissiveFactor,
            Metallic = m.Metallic,
            Roughness = m.Roughness,
            Options = item.MaterialOptions.GetValueOrDefault(m.Name) ?? MaterialOptions.DefaultsFor(m)
        }).ToList();
        return prop;
    }
    // Fitted for one of the mod's races: shown on that race's converted body, moving like its base.
    var raceTarget = bridge.RaceTarget(p, item);
    if (item.ForRaceId != null && raceTarget == null)
        return new PreviewInfo { Message = "That race has no body of its own yet. Convert its body first." };
    var previewBody = raceTarget?.Body.BodyKey ?? item.FitBody;
    if (string.IsNullOrEmpty(previewBody)) return new PreviewInfo();

    var body = game.GetBody(previewBody);
    var info = new PreviewInfo();
    if (raceTarget != null)
    {
        var raceBody = raceTarget.Value.Body;
        if (raceBody.GlbPath != null)
            info.BodyUrl = $"/api/projects/{p.Id}/files/{Files.WebGlb(store.ProjectDir(p), raceBody.GlbPath).Replace('\\', '/')}?t={raceBody.ReceivedAt?.Ticks}";
        string? BodyFile(string? rel) => rel == null ? null : $"/api/projects/{p.Id}/files/{rel.Replace('\\', '/')}?t={raceBody.ReceivedAt?.Ticks}";
        var bodyOptions = raceTarget.Value.BodyItem.MaterialOptions;
        info.BodyTextures = raceBody.Materials.Select(m => new PreviewTexture
        {
            Mesh = m.Mesh,
            Name = m.Name,
            BaseColorUrl = BodyFile(m.BaseColor),
            NormalUrl = BodyFile(m.Normal),
            MetalRoughUrl = BodyFile(m.MetalRough),
            OcclusionUrl = BodyFile(m.Occlusion),
            EmissiveUrl = BodyFile(m.Emissive),
            BaseColorFactor = m.BaseColorFactor,
            EmissiveFactor = m.EmissiveFactor,
            Metallic = m.Metallic,
            Roughness = m.Roughness,
            Options = bodyOptions.GetValueOrDefault(m.Name) ?? MaterialOptions.DefaultsFor(m)
        }).ToList();
        // What the game hides of the body under this item, so the viewer can do the same.
        if (raceBody.BodyRegions)
        {
            var values = game.BodyRegionValues;
            foreach (var name in game.HiddenAreasOf(item, raceBody.BodyKey))
            {
                if (!values.TryGetValue(name, out var value)) continue;
                info.HiddenRegionNames.Add(name);
                info.HiddenRegions.Add(value);
            }
        }
    }
    else if (item.Kind != ItemKind.Body)
    {
        // A race's own body replaces the stock body and head, so those are not shown with it.
        info.BodyUrl = Files.CacheUrl(game.GetBodyGlb(item.FitBody));
        var head = game.GetHeadGlb(item.FitBody);
        if (head != null) info.HeadUrl = Files.CacheUrl(head);
    }
    var splatter = game.GetSplatterPng();
    if (splatter != null) info.SplatterUrl = Files.CacheUrl(splatter);
    var anim = game.GetIdleAnimationGlb(previewBody);
    info.AnimationBody = previewBody;
    if (anim != null) info.AnimationUrl = Files.CacheUrl(anim);
    else info.Message = "No idle animation was found for this body; showing the bind pose.";

    // Show what this body would wear in game: its own fit, or the one it falls back to.
    var fitKey = raceTarget != null
        ? (item.Fits.ContainsKey(BlenderBridge.RaceFitKey(raceTarget.Value.Race)) ? BlenderBridge.RaceFitKey(raceTarget.Value.Race) : null)
        : bridge.ResolveFit(item, previewBody);
    if (fitKey == null) return info;
    var fit = item.Fits[fitKey];
    if (raceTarget == null && fitKey != body.AssetPrefix)
    {
        info.Message = $"No mesh has been fitted to {body.Label} yet. Showing the mesh fitted to {fit.BodyLabel ?? fitKey}, " +
                       "which is what this body wears in game until you fit one.";
    }
    if (fit.GlbPath != null && File.Exists(Path.Combine(store.ProjectDir(p), fit.GlbPath)))
    {
        // The timestamp defeats browser caching when a new mesh arrives.
        string? Url(string? rel) => rel == null ? null : $"/api/projects/{p.Id}/files/{rel.Replace('\\', '/')}?t={fit.ReceivedAt?.Ticks}";
        info.OutfitUrl = Url(Files.WebGlb(store.ProjectDir(p), fit.GlbPath));
        if (item.Kind == ItemKind.Body) info.Swing = SwingOf(p, item, store, bridge, game);
        info.OutfitTextures = fit.Materials.Select(m =>
        {
            var o = item.MaterialOptions.GetValueOrDefault(m.Name) ?? MaterialOptions.DefaultsFor(m);
            return new PreviewTexture
            {
                Mesh = m.Mesh,
                Name = m.Name,
                BaseColorUrl = Url(m.BaseColor),
                NormalUrl = Url(m.Normal),
                MetalRoughUrl = Url(m.MetalRough),
                OcclusionUrl = Url(m.Occlusion),
                EmissiveUrl = Url(m.Emissive),
                BaseColorFactor = m.BaseColorFactor,
                EmissiveFactor = m.EmissiveFactor,
                Metallic = m.Metallic,
                Roughness = m.Roughness,
                Options = o
            };
        }).ToList();
        // An in-game item keeps the game's own materials in the mod, so it is shown with them: the item's
        // colours through its colour mask and its see-through parts, whatever textures came back from Blender.
        if (item.StockItem != null)
        {
            try
            {
                var seedBody = !string.IsNullOrEmpty(item.SeedBody) ? item.SeedBody : previewBody;
                static string Norm(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
                foreach (var look in game.StockItemVisuals(item.StockItem.TemplateId, seedBody ?? "").SelectMany(game.StockLookFiles))
                {
                    if (look.BaseColor == null && look.Normal == null) continue;
                    var mine = info.OutfitTextures.FirstOrDefault(t => Norm(t.Mesh) == Norm(look.Mesh));
                    var options = System.Text.Json.JsonSerializer.Deserialize<MaterialOptions>(
                        System.Text.Json.JsonSerializer.Serialize(mine?.Options ?? new MaterialOptions(), Json.Options), Json.Options)!;
                    if (look.CutOut) options.Transparency = "cutout";
                    if (look.DoubleSided) options.DoubleSided = true;
                    var shown = new PreviewTexture
                    {
                        Mesh = look.Mesh,
                        Name = mine?.Name ?? look.Mesh,
                        BaseColorUrl = look.BaseColor == null ? mine?.BaseColorUrl : Files.CacheUrl(look.BaseColor),
                        NormalUrl = look.Normal == null ? mine?.NormalUrl : Files.CacheUrl(look.Normal),
                        MetalRoughUrl = mine?.MetalRoughUrl,
                        OcclusionUrl = mine?.OcclusionUrl,
                        BaseColorFactor = new[] { 1f, 1f, 1f, 1f },
                        Metallic = mine?.Metallic ?? 0f,
                        Roughness = mine?.Roughness ?? 0.7f,
                        Options = options
                    };
                    if (mine != null) info.OutfitTextures[info.OutfitTextures.IndexOf(mine)] = shown;
                    else info.OutfitTextures.Add(shown);
                }
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"The game's own look of “{item.DisplayName}” could not be prepared: {e.Message}");
            }
        }
    }
    return info;
});

// ---- blender

api.MapPost("/projects/{id}/items/{itemId}/blender", (string id, string itemId, bool? start, string? referenceBody, bool? restart, bool? fromStock, string? wear, ProjectStore store, BlenderBridge bridge) =>
{
    var p = RequireProject(store, id);
    var session = bridge.Launch(p, RequireItem(p, itemId), baseUrl, start ?? true, referenceBody, restart ?? false, fromStock ?? false, wear);
    return new { sessionDir = Path.GetDirectoryName(session.BlendPath), seed = session.SeedLabel };
});

// A set of armour: which pieces can share a Blender file with this one, and which game items seem to belong with it.
api.MapGet("/projects/{id}/items/{itemId}/set", (string id, string itemId, ProjectStore store, BlenderBridge bridge, GameData game) =>
{
    var p = RequireProject(store, id);
    var item = RequireItem(p, itemId);
    var mates = bridge.SetMates(p, item);
    var inMod = mates.Select(m => new SetMember(m.Id, m.DisplayName, m.Kind.ToString().ToLowerInvariant(), bridge.IsFitted(p, m))).ToList();
    var inGame = new List<SetSuggestion>();
    if (item.StockItem != null && item.ForRaceId != null)
    {
        var have = p.Items.Where(i => i.ForRaceId == item.ForRaceId && i.StockItem != null).Select(i => i.StockItem!.Stat).ToHashSet(StringComparer.OrdinalIgnoreCase);
        inGame = game.SetSuggestions(item.StockItem.Stat, item.StockItem.Name).Where(s => !have.Contains(s.Stat)).ToList();
    }
    return new SetInfo(inMod, inGame);
});
// Adds game items of the same set to the mod, to be fitted for the same race as this one.
api.MapPost("/projects/{id}/items/{itemId}/set/add", (string id, string itemId, SetAddInput input, ProjectStore store, GameData game) =>
{
    var p = RequireProject(store, id);
    var item = RequireItem(p, itemId);
    if (item.StockItem == null || item.ForRaceId == null) throw new UserError("Pieces of a set can be added to an in-game item that is fitted for one of this mod's races.");
    var offered = game.SetSuggestions(item.StockItem.Stat, item.StockItem.Name).ToDictionary(s => s.Stat, StringComparer.OrdinalIgnoreCase);
    foreach (var stat in input.Stats.Distinct(StringComparer.OrdinalIgnoreCase))
    {
        if (!offered.TryGetValue(stat, out var s)) continue;
        if (p.Items.Any(i => i.ForRaceId == item.ForRaceId && string.Equals(i.StockItem?.Stat, s.Stat, StringComparison.OrdinalIgnoreCase))) continue;
        var piece = new ModItem
        {
            Kind = Enum.Parse<ItemKind>(s.Kind, ignoreCase: true),
            DisplayName = s.Name,
            StockItem = new StockItemRef { Stat = s.Stat, TemplateId = s.TemplateId, Name = s.Name },
            ForRaceId = item.ForRaceId,
            SeedBody = item.SeedBody,
            FitBody = item.FitBody,
            Bodies = item.Bodies.ToList(),
            Spawn = new SpawnOptions { TutorialChest = false, DebugSpell = item.Spawn.DebugSpell }
        };
        piece.StatName = ProjectStore.MakeStatName(p, piece);
        p.Items.Add(piece);
    }
    store.Save(p);
    return p;
});
api.MapPost("/projects/{id}/items/{itemId}/blender-set", (string id, string itemId, bool? start, SetOpenInput input, ProjectStore store, BlenderBridge bridge) =>
{
    var p = RequireProject(store, id);
    var others = input.ItemIds.Distinct().Where(x => x != itemId).Select(x => RequireItem(p, x)).ToList();
    var session = bridge.LaunchSet(p, RequireItem(p, itemId), others, baseUrl, start ?? true);
    return new { sessionDir = Path.GetDirectoryName(session.BlendPath), seed = session.SeedLabel };
});

api.MapPost("/projects/{id}/items/{itemId}/reconvert", (string id, string itemId, ProjectStore store, BlenderBridge bridge) =>
{
    var p = RequireProject(store, id);
    bridge.Reconvert(p, RequireItem(p, itemId));
    return p;
});

api.MapPost("/blender/submit", (BlenderSubmit submit, BlenderBridge bridge) => new { message = bridge.Receive(submit) });

// ---- build, install, launch

api.MapPost("/projects/{id}/build", (string id, ProjectStore store, ModBuilder mods) => mods.Build(RequireProject(store, id)));
api.MapPost("/projects/{id}/install", (string id, ProjectStore store, GameLauncher launcher) => launcher.Install(RequireProject(store, id)));
// Live fitting: changed models and textures go into the running game's folder as loose files.
api.MapGet("/projects/{id}/live", (string id, ProjectStore store, LiveFitting live) => live.Status(RequireProject(store, id)));
api.MapPost("/projects/{id}/live/on", (string id, ProjectStore store, LiveFitting live) => live.TurnOn(RequireProject(store, id)));
api.MapPost("/projects/{id}/live/off", (string id, ProjectStore store, LiveFitting live) => live.TurnOff(RequireProject(store, id)));
api.MapPost("/projects/{id}/live/push", (string id, ProjectStore store, LiveFitting live) => live.Push(RequireProject(store, id).Id));
api.MapPost("/projects/{id}/launch", (string id, ProjectStore store, GameLauncher launcher) =>
{
    RequireProject(store, id);
    launcher.Launch();
    return new { started = true };
});

app.MapFallbackToFile("index.html");

app.Lifetime.ApplicationStarted.Register(() =>
{
    Console.WriteLine($"BG3 Mod Maker running at {baseUrl}");
    if (!args.Contains("--no-browser")) Shell.OpenAppWindow(baseUrl);
});

app.Lifetime.ApplicationStopping.Register(() => tidy.Dispose());
app.Run();

record ProjectInput(string Name, string? Author, string? Description);
record ItemInput(ItemKind Kind);
record SetAddInput(List<string> Stats);
record SetOpenInput(List<string> ItemIds);
record FileText(string Text);
record ClassInput(string? BaseId, string? ParentId, bool? WithSubclasses);

partial class Program
{
    /// <summary>A name not taken yet: the name itself, or with 2, 3… after it.</summary>
    internal static string Unique(string baseName, Func<string, bool> taken)
    {
        var name = baseName;
        for (var n = 2; taken(name); n++) name = baseName + n;
        return name;
    }
}

record RaceInput(string? BaseRaceId);
record IconUpload(string DataUrl);

/// <summary>The piece on its swinging skeleton, the bones that swing, and how (the item's own settings).</summary>
public class SwingPreview
{
    public string Url { get; set; } = "";
    public List<string> Bones { get; set; } = new();
    public SwingSetting? Settings { get; set; }
}

public class PreviewInfo
{
    public string? BodyUrl { get; set; }
    public string? HeadUrl { get; set; }
    /// <summary>The game's blood (red) / dirt (green) splatter texture.</summary>
    public string? SplatterUrl { get; set; }
    public string? OutfitUrl { get; set; }
    public string? AnimationUrl { get; set; }
    /// <summary>The body whose animations fit this preview, for choosing another one than the idle stance.</summary>
    public string? AnimationBody { get; set; }
    public string? Message { get; set; }
    public List<PreviewTexture> OutfitTextures { get; set; } = new();
    /// <summary>Materials of the body when it is one of the mod's own races, so it is shown as it looks in game.</summary>
    public List<PreviewTexture> BodyTextures { get; set; } = new();
    /// <summary>Region marks (the body's green vertex colour, 0-255) the shown item hides in game.</summary>
    /// <summary>More stock pieces shown with the body (its default hair…), each a GLB on its own rig.</summary>
    public List<string> ExtraUrls { get; set; } = new();
    /// <summary>The body's private-parts piece, which the viewer shows only on request.</summary>
    public List<string> PrivateUrls { get; set; } = new();
    /// <summary>A race body's private part on the game's swinging bones, for the viewer to show moving.</summary>
    public SwingPreview? Swing { get; set; }
    public List<int> HiddenRegions { get; set; } = new();
    public List<string> HiddenRegionNames { get; set; } = new();
}

public class PreviewTexture
{
    public string Mesh { get; set; } = "";
    /// <summary>Blender material name (the key for material options).</summary>
    public string Name { get; set; } = "";
    public string? BaseColorUrl { get; set; }
    public string? NormalUrl { get; set; }
    public string? MetalRoughUrl { get; set; }
    public string? OcclusionUrl { get; set; }
    public string? EmissiveUrl { get; set; }
    public float[] EmissiveFactor { get; set; } = { 0f, 0f, 0f };
    /// <summary>The options in effect (saved ones, or the defaults for this material).</summary>
    public MaterialOptions Options { get; set; } = new();
    public float[] BaseColorFactor { get; set; } = { 0.8f, 0.8f, 0.8f, 1f };
    public float Metallic { get; set; }
    public float Roughness { get; set; } = 0.8f;
}

public static class Files
{
    /// <summary>Serve a file from below <paramref name="root"/>, refusing anything that escapes it.</summary>
    public static IResult Serve(string root, string relative)
    {
        var rootFull = Path.GetFullPath(root) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, relative));
        if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase) || !File.Exists(full)) return Results.NotFound();
        var type = Path.GetExtension(full).ToLowerInvariant() switch
        {
            ".glb" => "model/gltf-binary",
            ".gltf" => "model/gltf+json",
            ".png" => "image/png",
            ".jpg" => "image/jpeg",
            ".webp" => "image/webp",
            ".json" => "application/json",
            _ => "application/octet-stream"
        };
        // With the file's time and a tag, a browser that already has it gets a short "not changed" instead.
        var info = new FileInfo(full);
        var tag = new Microsoft.Net.Http.Headers.EntityTagHeaderValue($"\"{info.LastWriteTimeUtc.Ticks:x}-{info.Length:x}\"");
        return Results.File(full, type, lastModified: info.LastWriteTimeUtc, entityTag: tag, enableRangeProcessing: true);
    }

    /// <summary>
    /// The address part of a preview model for the browser: its smaller copy (shape keys packed), made on first
    /// use and again when the model is newer; the model itself when there is nothing to gain or packing fails.
    /// </summary>
    public static string WebGlb(string projectDir, string relative)
    {
        try
        {
            var full = Path.Combine(projectDir, relative);
            if (!full.EndsWith(".glb", StringComparison.OrdinalIgnoreCase) || !File.Exists(full)) return relative;
            var packed = full[..^4] + ".web.glb";
            var none = full[..^4] + ".web.none";
            var stamp = File.GetLastWriteTimeUtc(full);
            if (File.Exists(packed) && File.GetLastWriteTimeUtc(packed) >= stamp) return relative[..^4] + ".web.glb";
            if (File.Exists(none) && File.GetLastWriteTimeUtc(none) >= stamp) return relative;
            if (new FileInfo(full).Length < 2 * 1024 * 1024) return relative;
            lock (WebGlbLock)
            {
                if (ModelConverter.PackPreviewGlb(full, packed)) return relative[..^4] + ".web.glb";
                File.WriteAllText(none, "packing this model saves nothing");
            }
        }
        catch (Exception e) { Console.Error.WriteLine($"The preview model could not be packed: {e.Message}"); }
        return relative;
    }

    private static readonly object WebGlbLock = new();

    public static string CacheUrl(string absolutePath)
    {
        var rel = Path.GetRelativePath(SettingsStore.CacheDir, absolutePath).Replace('\\', '/');
        return "/api/cache/" + string.Join('/', rel.Split('/').Select(Uri.EscapeDataString));
    }
}

public static class Shell
{
    public static void OpenFolder(string path)
    {
        if (Directory.Exists(path)) Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { path } });
    }

    /// <summary>Open the UI as a chromeless app window in Edge, falling back to the default browser.</summary>
    public static void OpenAppWindow(string url)
    {
        var edge = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft", "Edge", "Application", "msedge.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Microsoft", "Edge", "Application", "msedge.exe")
        }.FirstOrDefault(File.Exists);
        try
        {
            if (edge != null) Process.Start(new ProcessStartInfo(edge) { ArgumentList = { $"--app={url}", "--window-size=1500,900" } });
            else Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"Could not open a browser window ({e.Message}). Open {url} manually.");
        }
    }
}
