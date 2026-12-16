using System.Globalization;
using System.Text;
using fishSight_API.Entities;

namespace fishSight_API.Submissions;

/// <summary>
/// How submissions are arranged in Drive, under GoogleDrive:RootFolder. A photo's place follows
/// its review: the uploader moves and renames it when an admin reviews it on the admin page.
///
///   Recognized Images/Tilapia/   photos of a known species: samples (under the app's guess) and
///                                photos an admin identified. A species' folder is made when its
///                                first photo arrives.
///   Unrecognized Images/         photos the app couldn't recognize, until an admin identifies
///                                them (then they move to Recognized Images/&lt;species&gt;); also
///                                those NFRDI couldn't identify
///   Rejected/                    not usable (no fish, blurry, duplicate…)
///
/// Every photo needs the submission's User, SuggestedFish, ReviewedFish and Reviewer loaded.
/// </summary>
public static class DriveLayout
{
    public const string Recognized = "Recognized Images";
    public const string Unrecognized = "Unrecognized Images";
    public const string Rejected = "Rejected";

    /// <summary>The species the photo shows as far as we know: the admin's answer, else the app's guess for a sample.</summary>
    public static string? Species(PhotoSubmission s) => s.ReviewStatus switch
    {
        ReviewStatuses.Identified or ReviewStatuses.Confirmed => s.ReviewedFish?.GeneralName,
        ReviewStatuses.Pending when s.Kind == SubmissionKinds.Sample => s.SuggestedFish?.GeneralName,
        _ => null,
    };

    public static IReadOnlyList<string> Folder(PhotoSubmission s) =>
        s.ReviewStatus == ReviewStatuses.Rejected ? new[] { Rejected }
        : Species(s) is { } species ? new[] { Recognized, species }
        : new[] { Unrecognized };

    /// <summary>e.g. "2026-12-16_000042_Tilapia.jpg".</summary>
    public static string FileName(PhotoSubmission s)
    {
        var label = Species(s) ?? (s.ReviewStatus == ReviewStatuses.Rejected ? "rejected" : "unidentified");
        var extension = s.ContentType == "image/png" ? ".png" : ".jpg";
        return $"{s.CreatedAt:yyyy-MM-dd}_{s.Id:D6}_{label}{extension}";
    }

    /// <summary>Shown in Drive's "Details" panel.</summary>
    public static string Description(PhotoSubmission s)
    {
        var guess = s.SuggestedFish?.GeneralName;
        var text = new StringBuilder();
        text.AppendLine($"FinSnap submission #{s.Id}");
        text.AppendLine(s.Kind == SubmissionKinds.Sample ? "Type: training sample" : "Type: needs identification");
        text.AppendLine($"Sent by: {s.User.Email}");
        text.AppendLine($"Received: {s.CreatedAt:yyyy-MM-dd HH:mm} UTC");
        if (s.TakenAt != null) text.AppendLine($"Taken: {s.TakenAt:yyyy-MM-dd HH:mm} UTC");
        if (guess != null)
            text.AppendLine($"App's guess: {guess}" + (s.AiConfidence is { } c ? $" ({c:P0} sure)" : ""));
        if (s.Latitude != null && s.Longitude != null)
            text.AppendLine($"Location: {s.Latitude.Value.ToString(CultureInfo.InvariantCulture)}, {s.Longitude.Value.ToString(CultureInfo.InvariantCulture)}");
        if (!string.IsNullOrWhiteSpace(s.Note)) text.AppendLine($"Note: {s.Note}");

        if (s.ReviewStatus != ReviewStatuses.Pending)
        {
            text.AppendLine();
            text.AppendLine($"Review: {ReviewLabel(s)}");
            if (s.Reviewer != null) text.AppendLine($"Reviewed by: {s.Reviewer.Email}, {s.ReviewedAt:yyyy-MM-dd HH:mm} UTC");
            if (!string.IsNullOrWhiteSpace(s.ReviewNote)) text.AppendLine($"Review note: {s.ReviewNote}");
        }
        return text.ToString().TrimEnd();
    }

    static string ReviewLabel(PhotoSubmission s) => s.ReviewStatus switch
    {
        ReviewStatuses.Identified => $"identified as {s.ReviewedFish?.GeneralName}",
        ReviewStatuses.Confirmed => $"confirmed as {s.ReviewedFish?.GeneralName}",
        ReviewStatuses.Unidentifiable => "couldn't be identified",
        ReviewStatuses.Rejected => "rejected",
        _ => s.ReviewStatus,
    };
}
