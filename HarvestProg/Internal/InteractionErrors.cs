using System;
using System.Linq;
using Dalamud.Game;
using Dalamud.Game.Chat;
using Dalamud.Game.Text.SeStringHandling;
using Lumina.Excel.Sheets;

namespace HarvestProg.Internal;

/// <summary>
/// Notices when the game refuses an interaction:
///   "Unable to execute action from this location."    (standing in the wrong place: TooFarSince)
///   "This crop has already been sufficiently fertilized." (AlreadyFertilizedSince)
///   "Unable to execute command. You must be within the estate." (OutsideEstateSince)
///
/// The game shows these as the red error text in the middle of the screen (an "error toast") and may also
/// print them in chat, so both are watched. Every action that paths somewhere and then interacts
/// should check TooFarSince() after interacting, and walk closer with <see cref="Approach"/> if it's true.
///
/// The messages are looked up in the game's LogMessage sheet by their English text, then matched in the
/// client's own language with GameText, so this works whatever language the game runs in.
/// </summary>
internal sealed class InteractionErrors : IDisposable
{
    private sealed class Watched(string englishText)
    {
        public readonly string EnglishText = englishText;
        public uint     Row;
        public DateTime LastSeen = DateTime.MinValue;
    }

    private static readonly Watched TooFar            = new("Unable to execute action from this location");
    private static readonly Watched AlreadyFertilized = new("This crop has already been sufficiently fertilized");
    private static readonly Watched OutsideEstate     = new("Unable to execute command. You must be within the estate");
    private static readonly Watched[] All             = [TooFar, AlreadyFertilized, OutsideEstate];

    public InteractionErrors()
    {
        // GetExcelSheet with a language reads that language's text, whatever the client is set to.
        var sheet = Plugin.DataManager.GetExcelSheet<LogMessage>(ClientLanguage.English);
        foreach (var watched in All)
        {
            watched.Row = sheet.FirstOrDefault(row => row.Text.ExtractText().StartsWith(watched.EnglishText, StringComparison.OrdinalIgnoreCase)).RowId;
            if (watched.Row == 0)
                Plugin.Log.Warning($"LogMessage \"{watched.EnglishText}\" not found; it won't be detected.");
        }

        Plugin.ChatGui.ChatMessage  += OnChatMessage;
        Plugin.ToastGui.ErrorToast += OnErrorToast;
    }

    public void Dispose()
    {
        Plugin.ChatGui.ChatMessage  -= OnChatMessage;
        Plugin.ToastGui.ErrorToast -= OnErrorToast;
    }

    /// <summary>True if the game said "Unable to execute action from this location" at or after since.</summary>
    public static bool TooFarSince(DateTime since)
        => TooFar.LastSeen >= since;

    /// <summary>True if the game said "This crop has already been sufficiently fertilized." at or after since.</summary>
    public static bool AlreadyFertilizedSince(DateTime since)
        => AlreadyFertilized.LastSeen >= since;

    /// <summary>True if the game said "You must be within the estate" (standing outside its fence) at or after since.</summary>
    public static bool OutsideEstateSince(DateTime since)
        => OutsideEstate.LastSeen >= since;

    private static void Check(string text)
    {
        foreach (var watched in All)
        {
            if (watched.Row != 0 && GameText.Matches(text, watched.Row))
                watched.LastSeen = DateTime.UtcNow;
        }
    }

    private void OnChatMessage(IChatMessage message)
        => Check(message.Message.TextValue);

    private void OnErrorToast(ref SeString message, ref bool isHandled)
        => Check(message.TextValue);
}
