namespace Buddy.Core;

public sealed class PetSettings
{
    /// <summary>Size of the character on screen, in pixels.</summary>
    public double DisplaySize { get; set; } = 96;

    /// <summary>Milliseconds per animation frame.</summary>
    public int FrameMilliseconds { get; set; } = 220;

    public bool AlwaysOnTop { get; set; } = true;

    public bool StartWithWindows { get; set; }

    /// <summary>Reopen where it was left instead of the bottom-right corner.</summary>
    public bool RememberPosition { get; set; } = true;

    /// <summary>Now and then the pet strolls left or right along the screen (only when idle and the chat is closed).</summary>
    public bool Walk { get; set; } = true;

    /// <summary>Walking speed in pixels per second.</summary>
    public double WalkSpeed { get; set; } = 40;

    /// <summary>Average pause between two walks, in seconds.</summary>
    public int WalkPauseSeconds { get; set; } = 20;

    /// <summary>
    /// The built-in character: "bruce", a fawn greyhound in pixel art, 48 px with fine details (his collar takes the chat
    /// mode's colour); "bruce32", the same in classic 32 px; or "slime", the round character of the first versions
    /// (coloured with <see cref="LocalColor"/> / <see cref="ClaudeColor"/>).
    /// A <see cref="SpriteFolder"/> overrides either.
    /// </summary>
    public string Character { get; set; } = "bruce";

    /// <summary>Body colours of the slime character, per chat mode.</summary>
    public string LocalColor { get; set; } = "#7FD1AE";
    public string ClaudeColor { get; set; } = "#B99BF5";

    /// <summary>
    /// Optional folder with custom pixel art: one PNG per state (idle, think, work, alert, error), each a horizontal
    /// strip of square frames; "claude-&lt;state&gt;.png" overrides it in Claude mode. Missing files use the built-in art.
    /// </summary>
    public string SpriteFolder { get; set; } = "";
}
