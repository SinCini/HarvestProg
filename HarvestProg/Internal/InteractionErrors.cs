using System;
using System.Linq;
using Dalamud.Game;
using Dalamud.Game.Chat;
using Dalamud.Game.Text.SeStringHandling;
using Lumina.Excel.Sheets;

namespace HarvestProg.Internal;

/// <summary>
/// Notices when the game refuses an interaction because the character is standing in the wrong place:
/// "Unable to execute action from this location."
///
/// The game shows it as the red error text in the middle of the screen (an "error toast") and may also
/// print it in chat, so both are watched. Every action that paths somewhere and then interacts
/// should check TooFarSince() after interacting, and walk closer with <see cref="Approach"/> if it's true.
///
/// The message is looked up in the game's LogMessage sheet by its English text, then matched in the
/// client's own language with GameText, so this works whatever language the game runs in.
/// </summary>
internal sealed class InteractionErrors : IDisposable
{
    private const string EnglishText = "Unable to execute action from this location";

    private static uint     messageRow;
    private static DateTime lastSeen = DateTime.MinValue;

    public InteractionErrors()
    {
        // GetExcelSheet with a language reads that language's text, whatever the client is set to.
        messageRow = Plugin.DataManager.GetExcelSheet<LogMessage>(ClientLanguage.English)
            .FirstOrDefault(row => row.Text.ExtractText().StartsWith(EnglishText, StringComparison.OrdinalIgnoreCase))
            .RowId;
        if (messageRow == 0)
            Plugin.Log.Warning($"LogMessage \"{EnglishText}\" not found; out-of-range interactions won't be detected.");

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
        => lastSeen >= since;

    private static void Check(string text)
    {
        if (messageRow != 0 && GameText.Matches(text, messageRow))
            lastSeen = DateTime.UtcNow;
    }

    private void OnChatMessage(IChatMessage message)
        => Check(message.Message.TextValue);

    private void OnErrorToast(ref SeString message, ref bool isHandled)
        => Check(message.TextValue);
}
