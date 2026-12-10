namespace Buddy.Core;

/// <summary>Local speech-to-text with Whisper.</summary>
public sealed class VoiceSettings
{
    public bool Enabled { get; set; } = true;

    /// <summary>Whisper ggml model file; empty uses &lt;app data&gt;/Buddy/models/ggml-small.bin.</summary>
    public string ModelPath { get; set; } = "";

    public string Language { get; set; } = "it";

    /// <summary>Transcribe while speaking (the text appears in the box as you talk) instead of only at the end.</summary>
    public bool Live { get; set; } = true;
}
