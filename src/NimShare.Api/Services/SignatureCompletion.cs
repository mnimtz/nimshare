using NimShare.Core.Entities;

namespace NimShare.Api.Services;

/// <summary>
/// v1.12.28 (Codecheck 2): eine gemeinsame Regel, wann ein Beteiligter "fertig" ist.
/// Vorher stand sie viermal im Code (Finalizer, Sign-Controller, Start-Rescue,
/// "Abschluss erzwingen") und kannte keine Weiterleitung: Wer an jemand anderen
/// weitergeleitet hat, steht auf Declined mit "reassigned to …" und blockierte so
/// den Abschluss für immer.
/// </summary>
public static class SignatureCompletion
{
    public static bool IsReassigned(SignatureParticipant p) =>
        p.Status == SignatureParticipantStatus.Declined
        && (p.DeclinedReason ?? "").StartsWith("reassigned to ", StringComparison.Ordinal);

    public static bool IsDone(SignatureParticipant p) =>
        (p.Role == SignatureParticipantRole.Signer && p.Status == SignatureParticipantStatus.Signed)
        || (p.Role == SignatureParticipantRole.Viewer
            && (p.Status == SignatureParticipantStatus.Viewed || p.Status == SignatureParticipantStatus.Signed))
        || IsReassigned(p);
}
