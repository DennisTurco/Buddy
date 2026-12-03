namespace Buddy.Core.Llm;

/// <summary>
/// The local model's philosophical side: now and then it explains the why of things through a thinker's idea, to make
/// the user reflect, and says plainly when it quotes someone (who they were, in a few words), so each quote also teaches
/// something. Small models misremember quotes: an idea in its own words is preferred to invented exact words.
/// </summary>
public static class Philosophy
{
    /// <summary>The line every quote starts with, so the chat (and the user) can tell it apart.</summary>
    public const string QuoteMark = "📜";

    public static string Instruction => Prompts.PromptLibrary.Render("Local/philosophy");
}
