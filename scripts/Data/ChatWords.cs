using FishingGame.Core.Net;
using Godot;

namespace FishingGame.Data;

/// <summary>
/// Loads the chat word list from res://data/chat/blocked_words.txt through the engine-free ChatFilter.
/// A missing or unreadable file gives an empty filter, so chat still works, just unfiltered on this machine.
/// </summary>
public static class ChatWords
{
    public const string FilePath = "res://data/chat/blocked_words.txt";

    public static ChatFilter Load()
    {
        string text = FileAccess.GetFileAsString(FilePath);
        if (text.Length == 0)
        {
            GD.PushWarning($"{FilePath}: could not read the chat word list ({FileAccess.GetOpenError()}); chat is unfiltered");
            return ChatFilter.Empty;
        }

        var filter = ChatFilter.FromText(text);
        GD.Print($"ChatWords: loaded {filter.WordCount} words");
        return filter;
    }
}
