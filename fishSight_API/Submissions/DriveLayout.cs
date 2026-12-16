using System.Globalization;
using System.Text;
using fishSight_API.Entities;

namespace fishSight_API.Submissions;

/// <summary>
/// How submissions are arranged in Drive, under GoogleDrive:RootFolder:
///
///   Needs identification/2026-12/   "please identify" photos, by month
///   Training samples/Tilapia/       extra photos of recognized species
///   Reviewed/Tilapia/               moved here by the admin page (step 3)
///   Rejected/
/// </summary>
public static class DriveLayout
{
    public const string NeedsIdentification = "Needs identification";
    public const string TrainingSamples = "Training samples";
    public const string Reviewed = "Reviewed";
    public const string Rejected = "Rejected";

    public static IReadOnlyList<string> InitialFolder(PhotoSubmission s, string? speciesName) =>
        s.Kind == SubmissionKinds.Sample && speciesName != null
            ? new[] { TrainingSamples, speciesName }
            : new[] { NeedsIdentification, s.CreatedAt.ToString("yyyy-MM", CultureInfo.InvariantCulture) };

    /// <summary>e.g. "2026-12-16_000042_Tilapia.jpg".</summary>
    public static string FileName(PhotoSubmission s, string? speciesName)
    {
        var label = speciesName ?? "unidentified";
        var extension = s.ContentType == "image/png" ? ".png" : ".jpg";
        return $"{s.CreatedAt:yyyy-MM-dd}_{s.Id:D6}_{label}{extension}";
    }

    /// <summary>Shown in Drive's "Details" panel.</summary>
    public static string Description(PhotoSubmission s, string userEmail, string? speciesName)
    {
        var text = new StringBuilder();
        text.AppendLine($"FinSnap submission #{s.Id}");
        text.AppendLine(s.Kind == SubmissionKinds.Sample ? "Type: training sample" : "Type: needs identification");
        text.AppendLine($"Sent by: {userEmail}");
        text.AppendLine($"Received: {s.CreatedAt:yyyy-MM-dd HH:mm} UTC");
        if (s.TakenAt != null) text.AppendLine($"Taken: {s.TakenAt:yyyy-MM-dd HH:mm} UTC");
        if (speciesName != null)
            text.AppendLine($"App's guess: {speciesName}" + (s.AiConfidence is { } c ? $" ({c:P0} sure)" : ""));
        if (s.Latitude != null && s.Longitude != null)
            text.AppendLine($"Location: {s.Latitude.Value.ToString(CultureInfo.InvariantCulture)}, {s.Longitude.Value.ToString(CultureInfo.InvariantCulture)}");
        if (!string.IsNullOrWhiteSpace(s.Note)) text.AppendLine($"Note: {s.Note}");
        return text.ToString().TrimEnd();
    }
}
