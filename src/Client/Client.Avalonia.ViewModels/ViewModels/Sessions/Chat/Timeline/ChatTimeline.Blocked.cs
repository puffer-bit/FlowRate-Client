using System;
using System.Collections.Generic;
using System.Linq;

namespace Client.ViewModels.Sessions.Chat;

/// <summary>
/// Consecutive messages of blocked users of one day are folded into a line (<see cref="ChatBlockedRunVM"/>).
/// While there is such a line the rows no longer follow from the positions of the messages, so they are compared
/// with what should be shown; a chat without blocked users never comes here.
/// </summary>
public sealed partial class ChatTimeline
{
    private bool _isFolded;

    /// <summary>
    /// Folds and unfolds the messages after <see cref="ChatMessageVM.IsFromBlocked"/> of some has changed.
    /// </summary>
    public void Refold()
    {
        if (_isFolded || _messages.Any(message => message.IsFromBlocked))
            SyncRows();
    }

    /// <summary>Shows the run a message is folded in, so there is a row to scroll to.</summary>
    public void Reveal(ChatMessageVM message)
    {
        if (message.BlockedRun is { IsExpanded: false } run)
            run.Toggle();
    }

    public void UpdateTexts()
    {
        if (!_isFolded)
            return;
        foreach (var run in Items.OfType<ChatBlockedRunVM>())
            run.UpdateTexts();
    }

    /// <summary>
    /// Brings the rows to what the messages make now. The rows that stay keep their order, so it is enough to take
    /// out the ones that go and to put the new ones between those that stay.
    /// </summary>
    private void SyncRows()
    {
        var rows = BuildRows();
        var kept = rows.ToHashSet();
        for (var end = Items.Count; end > 0;)
        {
            if (kept.Contains(Items[end - 1]))
            {
                end--;
                continue;
            }

            var start = end - 1;
            while (start > 0 && !kept.Contains(Items[start - 1]))
                start--;
            Items.RemoveRange(start, end - start);
            end = start;
        }

        for (var index = 0; index < rows.Count;)
        {
            if (index < Items.Count && ReferenceEquals(Items[index], rows[index]))
            {
                index++;
                continue;
            }

            var next = index < Items.Count ? Items[index] : null;
            var end = index + 1;
            while (end < rows.Count && !ReferenceEquals(rows[end], next))
                end++;
            Items.InsertRange(index, rows.GetRange(index, end - index));
            index = end;
        }
    }

    private List<IMessageListItemVM> BuildRows()
    {
        var rows = new List<IMessageListItemVM>(_messages.Count + _separators.Count);
        // A run keeps its line, open or closed, while messages come to it or leave it. Two runs that became one
        // take the line of the first; a run that was split gives it to its first part
        var used = new HashSet<ChatBlockedRunVM>();
        DateTimeOffset? date = null;
        _isFolded = false;

        for (var index = 0; index < _messages.Count;)
        {
            var message = _messages[index];
            if (date != message.LocalSentTime.Date)
            {
                date = message.LocalSentTime.Date;
                rows.Add(_separators[date.Value]);
            }

            if (!message.IsFromBlocked)
            {
                message.BlockedRun = null;
                message.IsBlockedRunEnd = false;
                rows.Add(message);
                index++;
                continue;
            }

            var end = index + 1;
            while (end < _messages.Count && _messages[end].IsFromBlocked && _messages[end].LocalSentTime.Date == date)
                end++;

            var messages = _messages.GetRange(index, end - index);
            var run = messages.Select(blocked => blocked.BlockedRun)
                .FirstOrDefault(known => known != null && !used.Contains(known)) ?? new ChatBlockedRunVM(SyncRows);
            used.Add(run);
            run.Count = messages.Count;
            foreach (var blocked in messages)
            {
                blocked.BlockedRun = run;
                blocked.IsBlockedRunEnd = ReferenceEquals(blocked, messages[^1]);
            }

            rows.Add(run);
            if (run.IsExpanded)
                rows.AddRange(messages);
            _isFolded = true;
            index = end;
        }

        return rows;
    }
}
