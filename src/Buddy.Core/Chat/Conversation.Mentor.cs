using System.Collections.ObjectModel;

namespace Buddy.Core.Chat;

/// <summary>
/// The mentor's messages in the chat: questions waiting for an answer, and the side chat that keeps pills,
/// reviews and friendly chats out of the work chat.
/// </summary>
public sealed partial class Conversation
{
    // ---- Side chat: the mentor's off-topic talk (pills, reviews, chats), kept out of the work chat ---------------

    /// <summary>
    /// The mentor's off-topic messages and the answers to them. They live apart from <see cref="Entries"/>, so a pill
    /// or a chat never ends up in the middle of a task, nor does an answer to it go to the models by mistake.
    /// </summary>
    public ObservableCollection<ChatEntry> SideEntries { get; } = [];

    private Func<string, Task>? _sidePendingReply;
    private bool _showingSide;
    private int _unreadSide;

    /// <summary>The side chat is on screen (set by the bubble): what the user writes goes there.</summary>
    public bool ShowingSide
    {
        get => _showingSide;
        set
        {
            if (_showingSide == value)
            {
                return;
            }

            _showingSide = value;
            if (value)
            {
                UnreadSide = 0;
            }

            Notify(nameof(ShowingSide));
            Notify(nameof(HasPendingReply));
        }
    }

    /// <summary>Messages posted in the side chat while it was not on screen.</summary>
    public int UnreadSide
    {
        get => _unreadSide;
        private set { _unreadSide = value; Notify(nameof(UnreadSide)); }
    }

    /// <summary>The messages of the chat on screen.</summary>
    public ObservableCollection<ChatEntry> VisibleEntries => _showingSide ? SideEntries : Entries;

    /// <summary>What the side chat is for, said when the user writes there without a question to answer.</summary>
    public const string SideChatHint =
        "Qui il mentore ti porta pillole, ripassi e chiacchierate, separati dalla chat di lavoro. "
        + "Per scrivere a Claude o al modello locale torna alla chat di lavoro (💬 in alto); "
        + "per cominciare qualcosa qui: /chiacchiera o /pillola (anche /pillola ripasso) (/nuova svuota questa chat).";

    /// <summary>
    /// Posts a message of the mentor. With <paramref name="onReply"/> the next message the user writes
    /// (not a command) is passed to it instead of the models. <paramref name="offTopic"/> messages go to the side
    /// chat (<see cref="SideEntries"/>), and only an answer written there reaches them.
    /// </summary>
    public void PostMentor(string markdown, Func<string, Task>? onReply = null, IReadOnlyList<ChatAction>? actions = null, bool offTopic = false)
    {
        OnUi(() =>
        {
            var entries = offTopic ? SideEntries : Entries;
            ClearAwaitingReply(entries);
            if (offTopic)
            {
                _sidePendingReply = onReply;
            }
            else
            {
                _pendingReply = onReply;
            }

            var entry = new ChatEntry(Speaker.Mentor, markdown) { AwaitsReply = onReply is not null, Actions = actions ?? [] };
            ApplyQuickReplies(entry);
            entries.Add(entry);
            if (offTopic && !_showingSide)
            {
                UnreadSide++;
            }

            Notify(nameof(HasPendingReply));
            if (_petState == PetState.Idle)
            {
                PetState = PetState.Speak;
            }

            MentorPosted?.Invoke(markdown);
            if (!offTopic)
            {
                SaveToArchive();
            }
        });
    }

    /// <summary>
    /// The mentor's open question in the work chat is over once Claude or the local model answers after it: the chat
    /// has moved on, and the next message is for the model the user is talking to (e.g. the reply to Claude's own
    /// question), not an answer to the mentor that arrived minutes earlier.
    /// </summary>
    private void CloseMentorQuestionWhenAnswered(System.Collections.IList? added)
    {
        if (_pendingReply is null || added?.OfType<ChatEntry>().Any(e => e.Speaker is Speaker.Claude or Speaker.Local) != true)
        {
            return;
        }

        _pendingReply = null;
        foreach (var entry in Entries.Where(e => e.AwaitsReply))
        {
            entry.AwaitsReply = false;
        }

        Notify(nameof(HasPendingReply));
    }

    private void ClearAwaitingReply(ObservableCollection<ChatEntry>? entries = null) => OnUi(() =>
    {
        foreach (var entry in (entries ?? Entries).Where(e => e.AwaitsReply))
        {
            entry.AwaitsReply = false;
        }
    });

    /// <summary>The answer to a mentor's question when the user does not know: the mentor explains instead.</summary>
    public const string ExplainItReply = "Non lo so: spiegamelo tu, con un esempio.";

    /// <summary>"Spiegamelo tu" under the mentor's open question.</summary>
    public Task ExplainItAsync() => HasPendingReply ? SendAsync(ExplainItReply) : Task.CompletedTask;

    /// <summary>The user opened the chat: the pet stops waving.</summary>
    public void AcknowledgeMentor()
    {
        if (_petState == PetState.Speak)
        {
            PetState = PetState.Idle;
        }
    }

    /// <summary>
    /// A message written in the side chat: the answer to the mentor's open question there, one of the mentor's
    /// commands, or a plain line that starts a chat with the mentor on it. It never goes to the work models.
    /// </summary>
    private async Task SendSideAsync(string input)
    {
        if (input.Length == 0)
        {
            return; // only an attachment: it waits for the work chat
        }

        var (command, rest) = SplitCommand(input);
        if (_sidePendingReply is { } reply && (command is null || command == "/salta"))
        {
            _sidePendingReply = null;
            ClearAwaitingReply(SideEntries);
            Notify(nameof(HasPendingReply));
            AddSide(new ChatEntry(Speaker.User, input));
            await reply(command == "/salta" || input.Equals("salta", StringComparison.OrdinalIgnoreCase) ? "" : input);
            return;
        }

        if (command == "/nuova")
        {
            OnUi(() =>
            {
                _sidePendingReply = null;
                SideEntries.Clear();
                Notify(nameof(HasPendingReply));
            });
            return;
        }

        if (command is not null && _options.Value.Assistant.IsDisabled(command))
        {
            AddSide(new ChatEntry(Speaker.User, input));
            AddSide(new ChatEntry(Speaker.System, DisabledText(command)));
            return;
        }

        if (command is not null && Commands.Find(command) is { Command.Group: CommandGroup.Mentor } registered
            && await RunAsync(registered, new CommandCall(command, rest, input, null)))
        {
            return;
        }

        // A typo of a mentor's command ("/chiacchera"): say which one was meant, as the work chat does.
        if (command is not null
            && Commands.Closest(command, []) is { } meant
            && Commands.Find(meant) is { Command.Group: CommandGroup.Mentor })
        {
            AddSide(new ChatEntry(Speaker.User, input));
            AddSide(new ChatEntry(Speaker.System, $"Non conosco `{command}`: forse intendevi `{meant}`?"));
            return;
        }

        // A plain line with no question open: the user wants to talk, so the mentor starts a chat on it.
        const string chat = "/chiacchiera";
        if (command is null && !_options.Value.Assistant.IsDisabled(chat)
            && Commands.Find(chat) is { Command.Group: CommandGroup.Mentor } chatCommand
            && await RunMentorCommandAsync(chatCommand, new CommandCall(chat, input, input, null)))
        {
            return;
        }

        AddSide(new ChatEntry(Speaker.User, input));
        AddSide(new ChatEntry(Speaker.System, SideChatHint));
    }

    private void AddSide(ChatEntry entry) => OnUi(() => SideEntries.Add(entry));
}
