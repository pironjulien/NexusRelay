namespace NexusRelay;

/// <summary>
/// The frame around what another agent wrote, wherever it is shown: messages already had it, a progress note or a
/// reservation's reason came back bare in track, status, reservations and a refusal, as if the relay itself were speaking.
/// The marker is new each time, so the text cannot close it.
/// </summary>
public static class PeerText
{
    public static string Frame(string text, string? nonce = null)
    {
        nonce ??= RelayBox.RandomHex(4);
        return $"⟦relay:{nonce} …⟧ {text} ⟦/relay:{nonce}⟧";
    }

    /// <summary>A holder's own words: framed for the other agents, plain for the holder itself.</summary>
    public static string OfHolder(string text, string? holder, string reader) => text.Length == 0 || holder == reader ? text : Frame(text);
}
