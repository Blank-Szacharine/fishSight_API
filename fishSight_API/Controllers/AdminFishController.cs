using fishSight_API.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace fishSight_API.Controllers;

/// <summary>
/// Fish details for the admin page's "Fish" section: what the app's encyclopedia, species pages
/// and identification results show. Admin accounts only.
///
/// The app finds a recognized fish's details by its exact common name (api/fishes/ByName), so
/// common names must stay unique, and renaming a species the model recognizes stops the app
/// from showing its details after a photo until the model is retrained with the new name.
/// </summary>
[ApiController]
[Route("api/admin/fish")]
[Authorize]
[AdminOnly]
public class AdminFishController : ControllerBase
{
    const int MaxImageBytes = 2 * 1024 * 1024;
    const int MaxLocalNames = 30;

    readonly FinsapContext _db;
    readonly ILogger<AdminFishController> _logger;

    public AdminFishController(FinsapContext db, ILogger<AdminFishController> logger)
    {
        _db = db;
        _logger = logger;
    }

    int AdminId => AdminOnlyAttribute.UserId(HttpContext);

    // ---------- Species ----------

    [HttpGet]
    public async Task<ActionResult<List<AdminFishSummary>>> List(CancellationToken ct) =>
        await _db.Fish.AsNoTracking()
            .OrderBy(f => f.GeneralName)
            .Select(f => new AdminFishSummary(
                f.FishId, f.GeneralName, f.ScientificName,
                f.FishDescriptions.Select(d => d.FishFamilyNavigation!.Family).FirstOrDefault(),
                f.LocalNames.Select(n => n.LocalName1).ToList(),
                f.FishImg.Length > 0))
            .ToListAsync(ct);

    /// <summary>Families, water types and regions to choose from.</summary>
    [HttpGet("options")]
    public async Task<ActionResult<AdminFishOptions>> Options(CancellationToken ct) => new AdminFishOptions(
        await _db.FishFamilies.AsNoTracking().OrderBy(f => f.Family)
            .Select(f => new AdminFamily(f.Id, f.Family, f.Description, f.FishDescriptions.Count)).ToListAsync(ct),
        await _db.WaterTbls.AsNoTracking().OrderBy(w => w.Id).Select(w => new AdminChoice(w.Id, w.WaterType)).ToListAsync(ct),
        await _db.Regions.AsNoTracking().OrderBy(r => r.RegionId).Select(r => new AdminChoice(r.RegionId, r.RegionName)).ToListAsync(ct));

    [HttpGet("{id:int}")]
    public async Task<ActionResult<AdminFishDetail>> Get(int id, CancellationToken ct)
    {
        var detail = await Detail(id, ct);
        return detail == null ? NotFound(new { message = "No such species." }) : detail;
    }

    [HttpGet("{id:int}/image")]
    public async Task<IActionResult> Image(int id, CancellationToken ct)
    {
        var bytes = await _db.Fish.AsNoTracking().Where(f => f.FishId == id).Select(f => f.FishImg).SingleOrDefaultAsync(ct);
        if (bytes == null || bytes.Length == 0) return NotFound();
        Response.Headers.CacheControl = "private, no-cache";
        return File(bytes, ImageType(bytes) ?? "application/octet-stream");
    }

    [HttpPost]
    public async Task<ActionResult<AdminFishDetail>> Create(FishInput input, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(input.ImageBase64)) return Error("Add a photo of the species.");
        var (problem, image) = await Validate(input, existingId: null, ct);
        if (problem != null) return Error(problem);

        var fish = new Fish { FishImg = image! };
        Apply(fish, input);
        fish.FishDescriptions.Add(new FishDescription());
        fish.FishLengths.Add(new FishLength());
        ApplyDetails(fish, input);

        _db.Fish.Add(fish);
        await _db.SaveChangesAsync(ct);
        _logger.LogInformation("Admin {AdminId} added species {FishId} ({Name})", AdminId, fish.FishId, fish.GeneralName);

        return CreatedAtAction(nameof(Get), new { id = fish.FishId }, await Detail(fish.FishId, ct));
    }

    [HttpPut("{id:int}")]
    public async Task<ActionResult<AdminFishDetail>> Update(int id, FishInput input, CancellationToken ct)
    {
        var fish = await _db.Fish
            .Include(f => f.FishDescriptions).Include(f => f.FishLengths).Include(f => f.LocalNames)
            .Include(f => f.WaterEnvironments).Include(f => f.Environments)
            .SingleOrDefaultAsync(f => f.FishId == id, ct);
        if (fish == null) return NotFound(new { message = "No such species." });

        var (problem, image) = await Validate(input, existingId: id, ct);
        if (problem != null) return Error(problem);

        var renamed = fish.GeneralName != input.Name!.Trim();
        Apply(fish, input);
        if (image != null) fish.FishImg = image;
        if (fish.FishDescriptions.Count == 0) fish.FishDescriptions.Add(new FishDescription());
        if (fish.FishLengths.Count == 0) fish.FishLengths.Add(new FishLength());
        ApplyDetails(fish, input);

        await _db.SaveChangesAsync(ct);
        _logger.LogInformation("Admin {AdminId} updated species {FishId}{Renamed}", AdminId, id, renamed ? " (renamed)" : "");

        return await Detail(id, ct);
    }

    /// <summary>Only for species no submitted photo refers to: those photos' reviews would lose their species.</summary>
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        if (!await _db.Fish.AnyAsync(f => f.FishId == id, ct)) return NotFound(new { message = "No such species." });

        var photos = await _db.PhotoSubmissions.CountAsync(s => s.SuggestedFishId == id || s.ReviewedFishId == id, ct);
        if (photos > 0)
            return Conflict(new { message = $"{photos} submitted photo(s) are labelled with this species, so it can't be deleted. Edit it instead." });

        await using var tx = await _db.Database.BeginTransactionAsync(ct);
        await _db.FishDescriptions.Where(x => x.FishId == id).ExecuteDeleteAsync(ct);
        await _db.FishLengths.Where(x => x.FishId == id).ExecuteDeleteAsync(ct);
        await _db.LocalNames.Where(x => x.FishId == id).ExecuteDeleteAsync(ct);
        await _db.WaterEnvironments.Where(x => x.FishId == id).ExecuteDeleteAsync(ct);
        await _db.Environments.Where(x => x.FishId == id).ExecuteDeleteAsync(ct);
        await _db.Fish.Where(x => x.FishId == id).ExecuteDeleteAsync(ct);
        await tx.CommitAsync(ct);

        _logger.LogInformation("Admin {AdminId} deleted species {FishId}", AdminId, id);
        return NoContent();
    }

    // ---------- Families ----------

    [HttpPost("families")]
    public async Task<ActionResult<AdminFamily>> CreateFamily(FamilyInput input, CancellationToken ct)
    {
        if (await ValidateFamily(input, null, ct) is { } problem) return Error(problem);
        var family = new FishFamily { Family = input.Name!.Trim(), Description = (input.Description ?? "").Trim() };
        _db.FishFamilies.Add(family);
        await _db.SaveChangesAsync(ct);
        return new AdminFamily(family.Id, family.Family, family.Description, 0);
    }

    [HttpPut("families/{id:int}")]
    public async Task<ActionResult<AdminFamily>> UpdateFamily(int id, FamilyInput input, CancellationToken ct)
    {
        var family = await _db.FishFamilies.SingleOrDefaultAsync(f => f.Id == id, ct);
        if (family == null) return NotFound(new { message = "No such family." });
        if (await ValidateFamily(input, id, ct) is { } problem) return Error(problem);

        family.Family = input.Name!.Trim();
        family.Description = (input.Description ?? "").Trim();
        await _db.SaveChangesAsync(ct);
        return new AdminFamily(family.Id, family.Family, family.Description,
            await _db.FishDescriptions.CountAsync(d => d.FishFamily == id, ct));
    }

    [HttpDelete("families/{id:int}")]
    public async Task<IActionResult> DeleteFamily(int id, CancellationToken ct)
    {
        if (!await _db.FishFamilies.AnyAsync(f => f.Id == id, ct)) return NotFound(new { message = "No such family." });
        var used = await _db.FishDescriptions.CountAsync(d => d.FishFamily == id, ct);
        if (used > 0) return Conflict(new { message = used == 1
            ? "A species belongs to this family. Move it to another family first."
            : $"{used} species belong to this family. Move them to another family first." });
        await _db.FishFamilies.Where(f => f.Id == id).ExecuteDeleteAsync(ct);
        return NoContent();
    }

    // ---------- Helpers ----------

    async Task<(string? Problem, byte[]? Image)> Validate(FishInput input, int? existingId, CancellationToken ct)
    {
        var name = input.Name?.Trim() ?? "";
        var scientific = input.ScientificName?.Trim() ?? "";
        if (name.Length is 0 or > 50) return ("Enter the common name (up to 50 characters).", null);
        if (scientific.Length is 0 or > 50) return ("Enter the scientific name (up to 50 characters).", null);
        if (await _db.Fish.AnyAsync(f => f.FishId != existingId && f.GeneralName == name, ct))
            return ($"Another species is already called {name}. Common names must be different.", null);

        foreach (var (label, value) in new[] { ("Size at maturity", input.Maturity), ("Maximum length", input.MaxLength), ("Other size facts", input.OtherLength) })
            if ((value?.Length ?? 0) > 255) return ($"{label} must be at most 255 characters.", null);

        var localNames = CleanNames(input.LocalNames);
        if (localNames.Count > MaxLocalNames) return ($"At most {MaxLocalNames} local names.", null);
        if (localNames.Any(n => n.Length > 50)) return ("Each local name must be at most 50 characters.", null);

        if (input.FamilyId is { } familyId && !await _db.FishFamilies.AnyAsync(f => f.Id == familyId, ct))
            return ("Choose a family from the list.", null);

        var waters = (input.WaterIds ?? new()).Distinct().ToList();
        if (waters.Count > 0 && await _db.WaterTbls.CountAsync(w => waters.Contains(w.Id), ct) != waters.Count)
            return ("Unknown water type.", null);
        var regions = (input.RegionIds ?? new()).Distinct().ToList();
        if (regions.Count > 0 && await _db.Regions.CountAsync(r => regions.Contains(r.RegionId), ct) != regions.Count)
            return ("Unknown region.", null);

        if (string.IsNullOrEmpty(input.ImageBase64)) return (null, null);
        byte[] image;
        try
        {
            image = Convert.FromBase64String(input.ImageBase64);
        }
        catch (FormatException)
        {
            return ("The photo couldn't be read.", null);
        }
        if (image.Length > MaxImageBytes) return ($"The photo must be at most {MaxImageBytes / 1024 / 1024} MB.", null);
        if (ImageType(image) == null) return ("The photo must be a JPEG or PNG.", null);
        return (null, image);
    }

    static void Apply(Fish fish, FishInput input)
    {
        fish.GeneralName = input.Name!.Trim();
        fish.ScientificName = input.ScientificName!.Trim();
    }

    /// <summary>Text, size, local names, habitats and regions. Rows the app reads one of are kept to one.</summary>
    void ApplyDetails(Fish fish, FishInput input)
    {
        var description = fish.FishDescriptions.OrderBy(d => d.Id).First();
        description.Description = (input.Description ?? "").Trim();
        description.Distribution = (input.Distribution ?? "").Trim();
        description.Biology = (input.Biology ?? "").Trim();
        description.LifeCycle = (input.LifeCycle ?? "").Trim();
        description.FishFamily = input.FamilyId;

        var length = fish.FishLengths.OrderBy(l => l.Id).First();
        length.Maturity = (input.Maturity ?? "").Trim();
        length.MaxLength = (input.MaxLength ?? "").Trim();
        length.Other = (input.OtherLength ?? "").Trim();

        var names = CleanNames(input.LocalNames);
        foreach (var gone in fish.LocalNames.Where(n => !names.Contains(n.LocalName1, StringComparer.OrdinalIgnoreCase)).ToList())
        {
            fish.LocalNames.Remove(gone);
            _db.LocalNames.Remove(gone);
        }
        foreach (var name in names.Where(n => !fish.LocalNames.Any(x => string.Equals(x.LocalName1, n, StringComparison.OrdinalIgnoreCase))))
            fish.LocalNames.Add(new LocalName { LocalName1 = name });

        var waters = (input.WaterIds ?? new()).Distinct().ToList();
        foreach (var gone in fish.WaterEnvironments.Where(w => !waters.Contains(w.WaterId)).ToList())
        {
            fish.WaterEnvironments.Remove(gone);
            _db.WaterEnvironments.Remove(gone);
        }
        foreach (var water in waters.Where(w => fish.WaterEnvironments.All(x => x.WaterId != w)))
            fish.WaterEnvironments.Add(new WaterEnvironment { WaterId = water });

        var regions = (input.RegionIds ?? new()).Distinct().ToList();
        foreach (var gone in fish.Environments.Where(e => e.RegionId is not { } r || !regions.Contains(r)).ToList())
        {
            fish.Environments.Remove(gone);
            _db.Environments.Remove(gone);
        }
        foreach (var region in regions.Where(r => fish.Environments.All(x => x.RegionId != r)))
            fish.Environments.Add(new Entities.Environment { RegionId = region });
    }

    async Task<string?> ValidateFamily(FamilyInput input, int? existingId, CancellationToken ct)
    {
        var name = input.Name?.Trim() ?? "";
        if (name.Length is 0 or > 100) return "Enter the family name (up to 100 characters).";
        if (await _db.FishFamilies.AnyAsync(f => f.Id != existingId && f.Family == name, ct)) return $"There's already a family called {name}.";
        return null;
    }

    async Task<AdminFishDetail?> Detail(int id, CancellationToken ct) =>
        await _db.Fish.AsNoTracking()
            .Where(f => f.FishId == id)
            .Select(f => new AdminFishDetail(
                f.FishId, f.GeneralName, f.ScientificName,
                f.FishDescriptions.OrderBy(d => d.Id).Select(d => d.FishFamily).FirstOrDefault(),
                f.FishDescriptions.OrderBy(d => d.Id).Select(d => d.Description).FirstOrDefault() ?? "",
                f.FishDescriptions.OrderBy(d => d.Id).Select(d => d.Distribution).FirstOrDefault() ?? "",
                f.FishDescriptions.OrderBy(d => d.Id).Select(d => d.Biology).FirstOrDefault() ?? "",
                f.FishDescriptions.OrderBy(d => d.Id).Select(d => d.LifeCycle).FirstOrDefault() ?? "",
                f.FishLengths.OrderBy(l => l.Id).Select(l => l.Maturity).FirstOrDefault() ?? "",
                f.FishLengths.OrderBy(l => l.Id).Select(l => l.MaxLength).FirstOrDefault() ?? "",
                f.FishLengths.OrderBy(l => l.Id).Select(l => l.Other).FirstOrDefault() ?? "",
                f.LocalNames.OrderBy(n => n.Id).Select(n => n.LocalName1).ToList(),
                f.WaterEnvironments.Select(w => w.WaterId).Distinct().ToList(),
                f.Environments.Where(e => e.RegionId != null).Select(e => e.RegionId!.Value).Distinct().ToList(),
                _db.PhotoSubmissions.Count(s => s.SuggestedFishId == f.FishId || s.ReviewedFishId == f.FishId)))
            .SingleOrDefaultAsync(ct);

    static List<string> CleanNames(List<string>? names) =>
        (names ?? new()).Select(n => n.Trim()).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    static string? ImageType(byte[] b) =>
        b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF ? "image/jpeg"
        : b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47 ? "image/png"
        : null;

    BadRequestObjectResult Error(string message) => BadRequest(new { message });
}

public record AdminFishSummary(int Id, string Name, string ScientificName, string? Family, List<string> LocalNames, bool HasImage);

public record AdminFishDetail(int Id, string Name, string ScientificName, int? FamilyId,
    string Description, string Distribution, string Biology, string LifeCycle,
    string Maturity, string MaxLength, string OtherLength,
    List<string> LocalNames, List<int> WaterIds, List<int> RegionIds, int Photos);

public record AdminFamily(int Id, string Name, string Description, int Species);

public record AdminChoice(int Id, string Name);

public record AdminFishOptions(List<AdminFamily> Families, List<AdminChoice> Waters, List<AdminChoice> Regions);

/// <summary>A species from the admin page. ImageBase64 (JPEG or PNG) is required when adding, optional when editing.</summary>
public record FishInput(string? Name, string? ScientificName, int? FamilyId,
    string? Description, string? Distribution, string? Biology, string? LifeCycle,
    string? Maturity, string? MaxLength, string? OtherLength,
    List<string>? LocalNames, List<int>? WaterIds, List<int>? RegionIds, string? ImageBase64);

public record FamilyInput(string? Name, string? Description);
