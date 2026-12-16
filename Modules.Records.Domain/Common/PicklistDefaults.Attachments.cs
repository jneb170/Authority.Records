namespace Modules.Records.Domain.Common;

/// <summary>
/// Defaults for the attachments picklist (roadmap 1.8, D5, <c>Documents/specs/1.8-attachments.md</c>, "Settings"). The same
/// in every state. Written as rows by <c>AgencyDefaults</c> for a new agency and by the demo dataset; an existing agency
/// gets them the first time its list is read (A11).
/// </summary>
public static partial class PicklistDefaults
{
    private static IReadOnlyList<(string Value, string Label)> AttachmentDefaults(string picklistType) =>
        picklistType switch
        {
            PicklistTypes.AttachmentType =>
            [
                ("Photograph",        "Photograph"),
                ("ScenePhotograph",   "Scene photograph"),
                ("InjuryPhotograph",  "Injury photograph"),
                ("ScannedDocument",   "Scanned document"),
                ("SignedStatement",   "Signed statement"),
                ("ConsentForm",       "Consent form"),
                ("Receipt",           "Receipt"),
                ("DiagramOrSketch",   "Diagram or sketch"),
                ("CourtDocument",     "Court document"),
                ("Correspondence",    "Correspondence"),
                ("AudioRecording",    "Audio recording"),
                ("Other",             "Other"),
            ],
            _ => []
        };
}
