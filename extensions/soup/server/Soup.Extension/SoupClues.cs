using System.Text;

namespace Soup.Extension;

// 只接受已公开的问答、上板题号和猜想。保留原题中的否定词和数字，由玩家判断含义。
internal static class SoupClues
{
    private static string Key(string text) =>
        text.Normalize(NormalizationForm.FormKC).Trim().TrimEnd('?', '。', '!', '.').TrimEnd();

    internal static object Build(Guid roundId, long revision, IReadOnlyList<Question> questions,
        IReadOnlyList<Guess> guesses, IReadOnlyList<int> pins, string? draft)
    {
        var pinned = pins.ToHashSet();
        var ideas = guesses.Select((g, index) => new
        {
            number = index + 1, g.Author, g.Text, g.Source,
            answer = g.Source is int n ? questions[n - 1].Answer : null
        }).ToArray();
        var links = ideas.ToLookup(g => g.Source, g => g.number);
        var entries = questions.Select((q, index) => new
        {
            number = index + 1, q.Text, q.Answer, q.Reason, q.Previous,
            pinned = pinned.Contains(index + 1), guesses = links[index + 1].ToArray()
        }).ToArray();
        var byAnswer = entries.ToLookup(q => q.Answer);
        var history = entries.Where(q => q.Answer != null).ToLookup(q => Key(q.Text));
        // 主持人未传入草稿时，直接按当前待裁定原题查找，不把它自身算作历史答案。
        var query = draft ?? byAnswer[null].LastOrDefault()?.Text;
        var duplicates = history.Where(group => group.Count() > 1).Select(group => new
        {
            questions = group.Select(q => q.number).ToArray(),
            differentAnswers = group.Where(q => q.Answer != "改问").Select(q => q.Answer).Distinct().Count() > 1
        });
        return new
        {
            roundId, revision,
            confirmed = byAnswer["是"], excluded = byAnswer["否"], unrelated = byAnswer["无关"],
            rephrase = byAnswer["改问"], unanswered = byAnswer[null],
            pendingGuesses = ideas.Where(g => g.Source == null),
            linkedGuesses = ideas.Where(g => g.Source != null),
            matches = query == null ? [] : history[Key(query)].ToArray(), duplicates
        };
    }
}
