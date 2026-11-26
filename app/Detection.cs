using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace PrivacyMasker;

internal static class Detection
{
    private const int MaxCandidates = 3000;
    private const int MaxValueLength = 4096;
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(60);
    private static Regex Pattern(string expression) => new(expression, Options, Timeout);
    private const string User = @"[\p{L}\p{N}._%+'-]+";
    private const string Domain = @"(?:[\p{L}\p{N}](?:[\p{L}\p{N}-]*[\p{L}\p{N}])?\.)+[\p{L}]{2,63}";
    private static readonly Definition[] Standard =
    [
        new(Category.Email, Pattern(@"(?<![\w.%+@-])" + User + "@" + Domain + @"(?![\w@-])")),
        new(Category.Url, Pattern(@"(?<![\w])(?:[a-z][a-z0-9+.-]{1,15}://|www\.)[^\s<>""'、。；，|]+")),
        new(Category.Mac, Pattern(@"(?<![\w:])(?:[0-9a-f]{2}([:-]))(?:[0-9a-f]{2}\1){4}[0-9a-f]{2}(?![\w:]|[-:][0-9a-f]{2})")),
        new(Category.Mac, Pattern(@"(?<![\w.])(?:[0-9a-f]{4}\.){2}[0-9a-f]{4}(?![\w.])")),
        new(Category.IPv4, Pattern(@"(?<![\w./])(?:[0-9]{1,3}\.){3}[0-9]{1,3}(?:/[0-9]+(?![\w.]))?(?![\w.]|-\d)"), Address),
        new(Category.IPv6, Pattern(@"(?<![\w:])(?:[a-f0-9]{0,4}:){2,8}(?:(?:\d{1,3}\.){3}\d{1,3}|[a-f0-9]{0,4})(?:%[\w.-]+)?(?:/[0-9]+(?![\w.]))?(?![\w:])"), Address),
        new(Category.Card, Pattern(@"(?<![\w+.-])(?:\d[ \u00a0-]?){12,18}\d(?![- .]?\d|\w)"), Card),
        new(Category.Phone, Pattern(@"(?<![\w./+\d])(?:\+\d{1,3}[ -]?)?(?:\(\d{1,5}\)[ -]?)?\d(?:[ -]?\d){5,14}(?!\w|[ -]?\d|\.\d)"), Phone),
        new(Category.ProfilePath, Pattern(@"(?<![A-Z0-9])(?:[A-Z]:\\(?:Users|Documents and Settings)\\[^\\|<>""?*\t\r\n]+|%USERPROFILE%(?:\\[^|<>""?*\t\r\n]+)?)"), TrimPath),
        new(Category.FilePath, Pattern(@"(?<![A-Z0-9])[A-Z]:\\(?:[^|<>""?*\t\r\n]+)?"), TrimPath),
        new(Category.Unc, Pattern(@"(?<![\\\w])\\\\(?:\?\\UNC\\)?[^\\/:?*|<>""\s]+\\[^|<>""?*\t\r\n]+"), TrimPath),
        new(Category.Jwt, Pattern(@"(?<![\w-])eyJ[A-Za-z0-9_-]{4,}\.[A-Za-z0-9_-]{4,}\.[A-Za-z0-9_-]{4,}(?![\w-])")),
        new(Category.ApiKey, Pattern(@"(?<![\w-])(?:AKIA[A-Z0-9]{16}|AIza[A-Za-z0-9_-]{35}|sk_(?:live|test)_[A-Za-z0-9]{12,}|sk-(?:proj-)?[A-Za-z0-9_-]{18,})(?![\w-])")),
        new(Category.AccessToken, Pattern(@"(?<![\w-])(?:gh[pousr]_[a-z0-9]{20,}|github_pat_[a-z0-9_]{20,}|xox[baprs]-[a-z0-9-]{12,})(?![\w-])")),
        new(Category.AccessToken, Pattern(@"(?<!\w)Bearer[ ]+(?<value>[a-z0-9._~+/=-]{10,})(?![\w-])")),
    ];

    // A space in a label specification denotes the existing optional space, underscore or hyphen.
    private static readonly LabelDefinition[] Contextual =
    [
        Labels(Category.ApiKey, "api key", "client secret", "secret key", "APIキー"),
        Labels(Category.AccessToken, "access token", "refresh token", "auth token", "アクセストークン"),
        Labels(Category.Password, "password", "passphrase", "pwd", "パスワード", "暗証番号"),
        Labels(Category.Account, "account id", "account", "user name", "user id", "user",
            "login id", "login", "ユーザー名", "ユーザーID", "アカウントID", "アカウント", "ログインID")
    ];

    private sealed record LabelDefinition(Category Category, Regex Regex, Regex FragmentRegex);

    private static LabelDefinition Labels(Category category, params string[] labels)
    {
        Regex Build(bool fragments)
        {
            string boundary = fragments ? @"\x00*" : "";
            var alternatives = labels.Select(label => string.Join(boundary,
                label.Select(c => c == ' ' ? "[ _-]?" : Regex.Escape(c.ToString()))));
            return Pattern(@"(?<![\w])(?:" + string.Join("|", alternatives) + ")" +
                (fragments ? @"[ \x00]*" : "[ ]*") + "[:=]");
        }
        return new(category, Build(false), Build(true));
    }

    private sealed record Definition(Category Category, Regex Regex, Func<string, Category, (Category, int)?>? Validate = null);

    public static (Candidate[] Candidates, int Timeouts, int InvalidRules) Find(OcrLine[] lines, Preferences settings, CancellationToken token)
    {
        var custom = new List<(Rule Rule, Regex Regex)>();
        int invalidRules = 0;
        foreach (var rule in settings.Rules.Where(r => r.Enabled))
        {
            if (TryCompile(rule, out var pattern)) custom.Add((rule, pattern));
            else invalidRules++;
        }
        var labels = new FieldLabels(custom.Select(x => x.Rule));
        var rows = Rows(lines, labels, token);
        var results = new List<Candidate>();
        var keys = new Dictionary<(string Label, Rectangle Bounds), int>();
        var localSigns = new HashSet<(Category, CharacterSource)>();
        var timedOut = new HashSet<Regex>();
        for (int i = 0; i < rows.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var row = rows[i];
            foreach (var part in row.Parts)
            {
                var joined = part.JoinPunctuation();
                var addresses = part.JoinPunctuation(forAddress: true);
                foreach (var definition in Standard)
                {
                    if (timedOut.Contains(definition.Regex)) continue;
                    if (settings.Disabled.Contains(definition.Category) &&
                        (definition.Category is not (Category.IPv4 or Category.IPv6) || settings.Disabled.Contains(Category.Cidr))) continue;
                    if (definition.Category is Category.ProfilePath or Category.FilePath or Category.Unc && part.Text.Length > 1500)
                        continue;
                    var search = definition.Category switch
                    {
                        Category.IPv4 or Category.IPv6 => addresses,
                        Category.Email or Category.Url or Category.Mac or Category.ProfilePath or Category.FilePath or Category.Unc => joined,
                        _ => part
                    };
                    try
                    {
                        foreach (Match match in definition.Regex.Matches(search.Text))
                        {
                            var group = match.Groups["value"].Success ? match.Groups["value"] : match;
                            var validated = definition.Validate is { } validator ? validator(group.Value, definition.Category)
                                : (definition.Category, group.Length);
                            if (validated is not { } hit || hit.Item2 == 0 || settings.Disabled.Contains(hit.Item1)) continue;
                            int length = hit.Item1 == Category.Url ? group.Value.TrimEnd('.', ',', ')', ']', ';', ':').Length : hit.Item2;
                            Add(hit.Item1.ToString(), search.Areas(group.Index, length));
                        }
                    }
                    catch (RegexMatchTimeoutException) { timedOut.Add(definition.Regex); }
                }
            }

            foreach (var definition in Contextual)
            {
                string labelText = row.Text.LabelText;
                var pattern = ReferenceEquals(labelText, row.Text.Text) ? definition.Regex : definition.FragmentRegex;
                if (settings.Disabled.Contains(definition.Category) || timedOut.Contains(pattern)) continue;
                try
                {
                    foreach (Match match in pattern.Matches(labelText))
                        if (Right(row, match, row.Text.Bounds(match.Index, match.Length), labels) is { } value)
                        {
                            AddValue(definition.Category.ToString(), value);
                            localSigns.Add((definition.Category, row.Text.SourceAt(match.Index + match.Length - 1)));
                        }
                }
                catch (RegexMatchTimeoutException) { timedOut.Add(pattern); }
            }

            foreach (var (rule, pattern) in custom)
            {
                if (timedOut.Contains(pattern)) continue;
                try
                {
                    foreach (Match match in pattern.Matches(row.Text.Text))
                    {
                        if (match.Length == 0) continue;
                        var label = row.Text.Bounds(match.Index, match.Length);
                        if (label.IsEmpty && rule.Action != RuleAction.Right) continue;
                        switch (rule.Action)
                        {
                            case RuleAction.Match:
                                Add("@" + rule.Name, row.Text.Areas(match.Index, match.Length));
                                break;
                            case RuleAction.Line:
                                var origins = row.Text.Origins(match.Index, match.Length);
                                Add("@" + rule.Name, row.Text.Areas(0, row.Text.Length, origins),
                                    ambiguous: origins.Count != row.SourceLines);
                                break;
                            case RuleAction.Right:
                                if (Right(row, match, label, labels) is { } right)
                                    AddValue("@" + rule.Name, right);
                                break;
                            case RuleAction.Below:
                                if (Below(rows, i, label) is { } below)
                                    Add("@" + rule.Name, below.Areas, below.Ambiguous);
                                break;
                        }
                    }
                }
                catch (RegexMatchTimeoutException) { timedOut.Add(pattern); }
            }
        }
        foreach (var sequence in AssignmentSequences(rows, token))
        {
            if (sequence.Standard)
            {
                foreach (var definition in Contextual)
                    if (!settings.Disabled.Contains(definition.Category))
                        ReviewAssignments(definition.Category.ToString(), definition.FragmentRegex, sequence, definition.Category);
                continue;
            }
            foreach (var (rule, pattern) in custom)
            {
                if (rule.Action == RuleAction.Right)
                    ReviewAssignments("@" + rule.Name, pattern, sequence, customRegex: rule.Match == MatchKind.Regex);
            }
        }
        return (results.ToArray(), timedOut.Count, invalidRules);

        void ReviewAssignments(string name, Regex pattern, AssignmentSequence sequence,
            Category? standard = null, bool customRegex = false)
        {
            if (timedOut.Contains(pattern)) return;
            try
            {
                foreach (Match match in pattern.Matches(sequence.Text))
                    Observe(match);

                // Custom regex anchors and lookarounds may depend on the start or end of
                // a field. Also match them in field-local windows. If the work budget is
                // exhausted, leave this rule under review instead of silently skipping it.
                if (!customRegex) return;
                long budget = Math.Max(1_000_000L, 8L * sequence.Text.Length);
                int sign = -1;
                for (int line = 0; line + 1 < sequence.Lines.Length; line++)
                {
                    token.ThrowIfCancellationRequested();
                    int start = sequence.Starts[line];
                    if (sign < start) sign = sequence.Text.IndexOfAny([':', '='], start);
                    if (sign < 0) break;
                    int signLine = sequence.LineAt(sign);
                    if (signLine == line) continue;
                    int value = sequence.SkipSpaces(sign + 1);
                    if (value == sequence.Text.Length) break;
                    int end = sequence.EndOf(sequence.LineAt(value));
                    if ((budget -= 3L * (end - start)) < 0)
                    {
                        AddValue(name, new FieldValue([], true, true, null, null, false));
                        break;
                    }
                    int labelEnd = sign;
                    while (labelEnd > start && char.IsWhiteSpace(sequence.Text[labelEnd - 1])) labelEnd--;
                    foreach (int stop in new[] { labelEnd, sign + 1, end })
                        for (var match = pattern.Match(sequence.Text, start, stop - start);
                             match.Success; match = match.NextMatch()) Observe(match);
                }
            }
            catch (RegexMatchTimeoutException) { timedOut.Add(pattern); }

            void Observe(Match match)
            {
                token.ThrowIfCancellationRequested();
                if (match.Length == 0) return;
                int end = match.Index + match.Length;
                int sign = end - 1;
                if (sequence.Text[sign] is not (':' or '='))
                {
                    if (standard.HasValue) return;
                    sign = sequence.SkipSpaces(end);
                    if (sign == sequence.Text.Length || sequence.Text[sign] is not (':' or '=')) return;
                }
                int first = sequence.LineAt(sequence.SkipSpaces(match.Index));
                int last = sequence.LineAt(sign);
                if (first == last)
                {
                    // The visual pass handles local values with their original glyph geometry.
                    // A logical-only match can remain after words were reordered on screen.
                    if (!sequence.Logical || standard is not { } category ||
                        localSigns.Contains((category, sequence.Lines[last].Text.SourceAt(sign - sequence.Starts[last]))))
                        return;
                }
                int value = sequence.SkipSpaces(sign + 1);
                if (value == sequence.Text.Length) return;
                int valueLine = sequence.LineAt(value);
                Rectangle evidence = Rectangle.Empty;
                for (int i = first; i <= valueLine; i++)
                    evidence = UnionBounds(evidence, sequence.Lines[i].Bounds);
                AddValue(name, new FieldValue([], true, true, null,
                    evidence.IsEmpty ? null : [evidence], false));
            }
        }

        void AddValue(string label, FieldValue value) => Add(label, value.Areas, value.Ambiguous, value.Incomplete,
            value.NextFieldLeft, value.PossibleTail, value.CanConfirmExtent);

        void Add(string label, Rectangle[] areas, bool ambiguous = false, bool incomplete = false,
            int? nextFieldLeft = null, Rectangle[]? possibleTail = null, bool canConfirmExtent = false)
        {
            if (areas.Length == 0 && !incomplete) return;
            var key = (label, areas.Aggregate(Rectangle.Empty, UnionBounds));
            if (keys.TryGetValue(key, out int index))
            {
                var previous = results[index];
                if (!incomplete && !previous.Incomplete && !ambiguous && !previous.Ambiguous &&
                    nextFieldLeft == previous.NextFieldLeft && areas.SequenceEqual(previous.Areas)) return;
                bool mergedIncomplete = previous.Incomplete || incomplete;
                results[index] = previous with
                {
                    Areas = previous.Areas.Concat(areas).Distinct().ToArray(),
                    Incomplete = mergedIncomplete,
                    Ambiguous = previous.Ambiguous || ambiguous,
                    NextFieldLeft = previous.NextFieldLeft is { } first && nextFieldLeft is { } second ? Math.Max(first, second) : null,
                    PossibleTail = (previous.PossibleTail ?? []).Concat(possibleTail ?? []).Distinct().ToArray(),
                    CanConfirmExtent = mergedIncomplete && (!previous.Incomplete || previous.CanConfirmExtent) &&
                        (!incomplete || canConfirmExtent)
                };
                return;
            }
            if (results.Count >= MaxCandidates) throw new InvalidDataException();
            keys.Add(key, results.Count);
            results.Add(new Candidate(label, areas, ambiguous, incomplete, nextFieldLeft, possibleTail, canConfirmExtent));
        }
    }

    public static bool TryCompile(Rule rule, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Regex? pattern)
    {
        try { pattern = Compile(rule); return true; }
        catch (ArgumentException) { pattern = null; return false; }
    }

    private static Regex Compile(Rule rule)
    {
        string literal = rule.Match == MatchKind.Regex ? "" : Regex.Escape(rule.Pattern.Normalize(NormalizationForm.FormKC));
        string expression = rule.Match switch
        {
            MatchKind.Exact => $@"(?<![\p{{L}}\p{{N}}_]){literal}(?![\p{{L}}\p{{N}}_])",
            MatchKind.Contains => literal,
            MatchKind.Regex => rule.Pattern,
            _ => throw new InvalidDataException()
        };
        return new Regex(expression, RegexOptions.CultureInvariant |
            (rule.CaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase), Timeout);
    }

    private sealed record FieldValue(Rectangle[] Areas, bool Ambiguous, bool Incomplete, int? NextFieldLeft,
        Rectangle[]? PossibleTail, bool CanConfirmExtent);

    private static FieldValue? Right(Row row, Match match, Rectangle label, FieldLabels labels)
    {
        var mapped = row.Text;
        string text = mapped.Text;
        int start = match.Index + match.Length;
        bool separator = text.AsSpan(match.Index, match.Length).TrimEnd().EndsWith(":") ||
            text.AsSpan(match.Index, match.Length).TrimEnd().EndsWith("=");
        while (start < text.Length && char.IsWhiteSpace(text[start])) start++;
        if (!separator && start < text.Length && text[start] is ':' or '=')
        {
            separator = true;
            start++;
        }
        while (start < text.Length && char.IsWhiteSpace(text[start])) start++;
        int origin = mapped.OriginAt(match.Index);
        if (origin < 0) origin = row.FirstSourceLine;
        var reordered = row.EarlierBandReadLater is { } earlier && earlier.LastSourceLine > origin ? earlier : null;

        int labelSource = mapped.SourceWordAt(match.Index);
        if (start >= text.Length)
        {
            var inverted = mapped.ReorderedBefore(match.Index, labelSource, symbolsOnly: false);
            if (!separator || row.NextVisual is null && reordered is null && !inverted.Present) return null;
            Rectangle[] evidence = [.. new[]
            {
                row.NextVisual?.Bounds ?? Rectangle.Empty,
                reordered?.Bounds ?? Rectangle.Empty,
                inverted.Bounds
            }.Where(area => area.Width > 0 && area.Height > 0).Distinct()];
            return new FieldValue([], true, true, null, evidence.Length > 0 ? evidence : null, false);
        }
        var firstGlyph = mapped.Bounds(start, 1);
        bool sharedCoordinates = firstGlyph.IntersectsWith(label) && firstGlyph.Left < label.Right - 2;
        bool unclearPlacement = label.IsEmpty || firstGlyph.IsEmpty || firstGlyph.Left < label.Left ||
            firstGlyph.Left - label.Right > Math.Max(120, label.Height * 12);

        int limit = Math.Min(text.Length, start + MaxValueLength);
        int end = limit;
        int? nextLeft = null;
        int? tailStart = null;
        bool unknownExtent = sharedCoordinates || unclearPlacement;
        bool ambiguous = !separator || unknownExtent;
        char closeQuote = text[start] switch { '"' => '"', '\'' => '\'', '“' => '”', '‘' => '’', '「' => '」', '『' => '』', _ => '\0' };
        bool closed = false;
        bool structuredNext = false;
        if (closeQuote != '\0')
        {
            for (int i = start + 1; i < limit; i++)
            {
                if (text[i] == '\\' && i + 1 < text.Length) { i++; continue; }
                if (text[i] != closeQuote) continue;
                // Keep escaped and doubled quotes inside the value.
                if (i + 1 < text.Length && text[i + 1] == closeQuote) { i++; continue; }
                int after = i + 1;
                if (after < text.Length && !char.IsWhiteSpace(text[after]) && text[after] is not (',' or ';' or '|'))
                    continue;
                end = after;
                closed = true;
                break;
            }
            unknownExtent |= !closed;
            if (closed && end < text.Length)
            {
                int next = end;
                while (next < limit && char.IsWhiteSpace(text[next])) next++;
                // A closing quote followed by whitespace and a field assignment is
                // a structured boundary. Unclassified punctuation stays in the tail.
                if (next > end && next < limit && labels.StartAt(text, next).Match.Success)
                {
                    structuredNext = true;
                    var following = mapped.Bounds(next, 1);
                    if (!following.IsEmpty) nextLeft = following.Left;
                }
                else if (next < text.Length) tailStart = end;
            }
        }
        else
        {
            for (int i = start + 1; i < limit; i++)
            {
                if (text[i] == '|' && char.IsWhiteSpace(text[i - 1]) &&
                    i + 1 < limit && char.IsWhiteSpace(text[i + 1]))
                {
                    end = i;
                    tailStart = i;
                    break;
                }

                if (!char.IsWhiteSpace(text[i])) continue;
                int next = i;
                while (next < limit && char.IsWhiteSpace(text[next])) next++;
                if (next >= limit) break;
                var boundary = labels.StartAt(text, next);
                if (boundary.Match is { Success: true })
                {
                    end = i;
                    int previous = i - 1;
                    var before = mapped.Bounds(previous, 1);
                    var following = mapped.Bounds(next, 1);
                    int gap = following.Left - before.Right;
                    bool capRightMargin = boundary.Known && !before.IsEmpty && !following.IsEmpty && gap >= 0 &&
                        (mapped.OriginAt(previous) != mapped.OriginAt(next) ||
                            gap > Math.Max(20, Math.Max(before.Height, following.Height) * 3 / 2));
                    if (capRightMargin) nextLeft = following.Left;
                    // The gap and OCR origin guide the main mask's placement.
                    // Keep the remaining glyphs under review.
                    tailStart = next;
                    break;
                }
                if (text.AsSpan(i, next - i).Contains('\t'))
                {
                    end = i;
                    // The following fragment could be a continuation or a different column.
                    tailStart = next;
                    break;
                }
                i = next - 1;
            }
        }

        if (end == limit && !closed && limit < text.Length) tailStart ??= limit;
        while (end > start && char.IsWhiteSpace(text[end - 1])) end--;
        if (end <= start) return null;
        var areas = mapped.Areas(start, end - start);
        unknownExtent |= mapped.HasUnmappedGlyph(start, end) || mapped.HasOrderConflict(match.Index, end);
        if (nextLeft is { } edge && areas.Any(area => area.Right > edge))
        {
            unknownExtent = true;
            nextLeft = null;
        }
        var possibleTail = new List<Rectangle>();
        if (tailStart is { } index)
        {
            possibleTail.AddRange(mapped.Areas(index, limit - index));
            unknownExtent |= mapped.HasUnmappedGlyph(index, limit);
            if (limit < text.Length)
            {
                var remainder = mapped.SuffixBounds(limit);
                if (!remainder.IsEmpty) possibleTail.Add(remainder);
                unknownExtent = true;
            }
        }
        var continuation = structuredNext ? null : row.Continuation;
        bool hasContinuation = continuation is not null;
        int remaining = MaxValueLength - (tailStart is { } tail ? limit - tail : 0);
        for (; continuation is not null; continuation = continuation.Continuation)
        {
            var fragment = continuation.Text;
            if (fragment.Length > remaining)
            {
                possibleTail.Add(continuation.FlowBounds);
                unknownExtent = true;
                break;
            }
            possibleTail.AddRange(fragment.Areas(0, fragment.Length));
            unknownExtent |= fragment.HasUnmappedGlyph(0, fragment.Length);
            remaining -= fragment.Length;
        }
        // The visual chain only identifies areas we can inspect precisely. Its end
        // does not identify the end of the value. Keep detached evidence and leave
        // review pending when the exact extent cannot be established.
        if (closed)
        {
            var symbols = row.DetachedSymbols(structuredNext, origin);
            if (symbols.Present) KeepUncertain(symbols.Bounds);
        }
        else
        {
            if (row.AfterVisualFlow is { } detached) KeepUncertain(detached.Bounds);
            if (reordered is { } outOfOrder) KeepUncertain(outOfOrder.Bounds);
        }
        var preceding = mapped.ReorderedBefore(match.Index, labelSource, symbolsOnly: closed);
        if (preceding.Present) KeepUncertain(preceding.Bounds);

        bool needsExtentReview = tailStart is not null || hasContinuation;
        return new FieldValue(areas, ambiguous || needsExtentReview || unknownExtent, unknownExtent || needsExtentReview,
            nextLeft, possibleTail.Count > 0 ? possibleTail.ToArray() : null,
            !unknownExtent && possibleTail.Count > 0);

        void KeepUncertain(Rectangle evidence)
        {
            if (evidence.Width > 0 && evidence.Height > 0 && !possibleTail.Contains(evidence))
                possibleTail.Add(evidence);
            unknownExtent = true;
        }
    }

    private static bool IsPossibleSuffixSymbol(string text, int position) =>
        CharUnicodeInfo.GetUnicodeCategory(text, position) is
            UnicodeCategory.ConnectorPunctuation or UnicodeCategory.DashPunctuation or
            UnicodeCategory.OpenPunctuation or UnicodeCategory.ClosePunctuation or
            UnicodeCategory.InitialQuotePunctuation or UnicodeCategory.FinalQuotePunctuation or
            UnicodeCategory.OtherPunctuation or UnicodeCategory.MathSymbol or UnicodeCategory.CurrencySymbol or
            UnicodeCategory.ModifierSymbol or UnicodeCategory.OtherSymbol or UnicodeCategory.NonSpacingMark or
            UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;

    private static bool IsDetachedSeparator(string text, int position)
    {
        if (!IsPossibleSuffixSymbol(text, position)) return false;
        if (text[position] is ',' or ';' or '|' or '、' or '「' or '」' or '『' or '』') return true;
        bool leftWord = position > 0 && char.IsLetterOrDigit(text[position - 1]);
        bool rightWord = position + 1 < text.Length && char.IsLetterOrDigit(text[position + 1]);
        return !leftWord && !rightWord;
    }

    private sealed class FieldLabels
    {
        private static readonly string[] Known =
        [
            "Profile path", "Real IP detected", "Access token", "Refresh token", "Auth token", "VPN Config",
            "API key", "Client secret", "Secret key", "Password", "Passphrase", "Pwd",
            "Account ID", "Account", "User name", "Username", "User ID", "User", "Login ID", "Login",
            "グループ名", "ユーザー名", "ユーザーID", "アカウント", "アカウントID", "ログインID",
            "パスワード", "暗証番号", "APIキー", "アクセストークン"
        ];
        private static readonly Regex Generic = Pattern(@"\G[\p{L}_][\p{L}\p{N}_-]{1,25}[ ]*[:=](?![/\\:])(?=[ \t]*\S)");
        private readonly Regex known;

        public FieldLabels(IEnumerable<Rule> rules)
        {
            var alternatives = Known.Concat(rules.Where(r => r.Match != MatchKind.Regex)
                .Select(r => r.Pattern.Normalize(NormalizationForm.FormKC)))
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(x => x.Length).Select(Regex.Escape);
            known = Pattern(@"\G(?:" + string.Join("|", alternatives) + @")[ ]*[:=](?![/\\:])(?=[ \t]*\S)");
        }

        public (Match Match, bool Known) StartAt(string text, int start)
        {
            var match = known.Match(text, start);
            return match.Success ? (match, true) : (Generic.Match(text, start), false);
        }
    }

    private static readonly Regex FieldBoundary = Pattern(@"[ ]+(?=[\p{L}_][\p{L}\p{N}_-]{1,25}[ ]*[:=](?![/\\:]))");

    private static (Rectangle[] Areas, bool Ambiguous)? Below(Row[] rows, int index, Rectangle label)
    {
        Row row = rows[index];
        int reach = Math.Max(20, label.Height * 4);
        for (int i = index + 1; i < rows.Length && rows[i].Bounds.Top - row.Bounds.Bottom <= reach; i++)
        {
            if (rows[i].Bounds.Top < row.Bounds.Bottom - label.Height / 3) continue;
            var possible = rows[i].Parts
                .Select(part => (Part: part, Area: part.Bounds(0, part.Text.Length)))
                .Where(x => x.Area.Right > label.Left && Math.Abs(x.Area.Left - label.Left) <= Math.Max(14, label.Height * 2))
                .OrderBy(x => Math.Abs(x.Area.Left - label.Left)).ToArray();
            if (possible.Length == 0) continue;
            var part = possible[0].Part;
            // When the next row contains a field label at the same position, leave manual review to the operator.
            if (Regex.IsMatch(part.Text, @"^[\p{L}_][\p{L}\p{N}_ -]{1,30}[:=](?![/\\:])", Options, Timeout)) return null;
            return (part.Areas(0, part.Text.Length), true);
        }
        return null;
    }

    private static Row[] Rows(OcrLine[] lines, FieldLabels labels, CancellationToken token)
    {
        int ordinal = 0;
        var source = lines.Select((line, index) => new SourceLine(line, index,
            line.Words.Select(word => new SourceWord(word, index, ordinal++)).ToArray())).ToArray();
        var bands = new List<List<SourceLine>>();
        foreach (var entry in source.Where(entry => entry.Words.Length > 0).OrderBy(entry => entry.Line.Area.Top))
        {
            token.ThrowIfCancellationRequested();
            var line = entry.Line;
            var band = bands.LastOrDefault(x =>
            {
                var previous = x[0].Line.Area;
                int overlap = Math.Min(previous.Bottom, line.Area.Bottom) - Math.Max(previous.Top, line.Area.Top);
                return overlap > 0 && overlap * 2 >= Math.Min(previous.Height, line.Area.Height) &&
                    Math.Abs((previous.Top + previous.Bottom) - (line.Area.Top + line.Area.Bottom)) <=
                        Math.Max(previous.Height, line.Area.Height);
            });
            if (band is null) bands.Add([entry]);
            else band.Add(entry);
        }
        var rows = bands.Select(band =>
        {
            var words = band.SelectMany(entry => entry.Words).OrderBy(entry => entry.Word.Area.Left);
            var parts = new List<Mapped>();
            var temp = new Mapped();
            OcrWord? previous = null;
            foreach (var entry in words)
            {
                var word = entry.Word;
                if (previous is not null)
                {
                    int gap = word.Area.Left - previous.Area.Right;
                    int height = Math.Max(previous.Area.Height, word.Area.Height);
                    if (gap > Math.Max(20, height * 3 / 2))
                    {
                        parts.Add(temp);
                        temp = new Mapped();
                    }
                    else if (gap > height / 5 || !(CjkEnd(previous.Text, true) && CjkEnd(word.Text, false)))
                        temp.Append(" ", Rectangle.Empty);
                }
                temp.Append(entry);
                previous = word;
            }
            parts.Add(temp);
            return new Row(parts.ToArray(), band.Select(entry => entry.Line.Area).Aggregate(UnionBounds), band.ToArray(), labels);
        }).ToArray();

        for (int i = rows.Length - 2; i >= 0; i--)
        {
            var current = rows[i];
            var next = rows[i + 1];
            var a = current.Bounds;
            var b = next.Bounds;
            current.FollowingSymbols = next.Symbols.Merge(next.FollowingSymbols);
            current.DetachedFollowingSymbols = next.Symbols.Merge(next.DetachedFollowingSymbols);
            // A continuation can wrap within the same columns or shift sideways
            // into a nearby OCR band. Keep the full connected sequence.
            bool sharesColumns = b.Left < a.Right && a.Left < b.Right;
            bool adjacentHeight = b.Top - a.Bottom <= Math.Max(a.Height, b.Height);
            current.NextVisual = next;
            if (sharesColumns || adjacentHeight)
            {
                current.Continuation = next;
                current.FlowBounds = UnionBounds(current.FlowBounds, next.FlowBounds);
                current.AfterVisualFlow = next.AfterVisualFlow;
                current.DetachedFollowingSymbols = next.DetachedFollowingSymbols;
            }
            else current.AfterVisualFlow = next;
        }
        Row? latestByOcr = null;
        SymbolRow? earlierSymbols = null;
        foreach (var row in rows)
        {
            row.EarlierBandReadLater = latestByOcr;
            row.EarlierSymbols = earlierSymbols;
            if (latestByOcr is null || latestByOcr.LastSourceLine < row.LastSourceLine) latestByOcr = row;
            if (row.Symbols.Present) earlierSymbols = new SymbolRow(row, earlierSymbols);
        }
        return rows;
    }

    private sealed record SourceLine(OcrLine Line, int Index, SourceWord[] Words);
    private sealed record SourceWord(OcrWord Word, int Line, int Order);
    private readonly record struct CharacterSource(SourceWord? Word, int GlyphIndex, int Offset = 0);
    private readonly record struct ExtentEvidence(bool Present, Rectangle Bounds)
    {
        public ExtentEvidence Merge(ExtentEvidence next) =>
            new(Present || next.Present, UnionBounds(Bounds, next.Bounds));
    }

    private sealed record SymbolRow(Row Band, SymbolRow? Previous)
    {
        public int MaxOrigin { get; } = Math.Max(Band.LastSourceLine, Previous?.MaxOrigin ?? -1);
    }

    private sealed record BridgeLine(Mapped Text, Rectangle Bounds);

    private sealed record AssignmentSequence(string Text, BridgeLine[] Lines, int[] Starts, bool Standard, bool Logical)
    {
        public int LineAt(int index)
        {
            int line = Array.BinarySearch(Starts, index);
            return line >= 0 ? line : ~line - 1;
        }
        public int EndOf(int line) => line + 1 < Starts.Length ? Starts[line + 1] : Text.Length;
        public int SkipSpaces(int index)
        {
            while (index < Text.Length && (char.IsWhiteSpace(Text[index]) || Standard && Text[index] == '\0')) index++;
            return index;
        }
    }

    private static IEnumerable<AssignmentSequence> AssignmentSequences(Row[] rows, CancellationToken token)
    {
        if (rows.Length == 0) yield break;
        var physical = rows.Select(row => new BridgeLine(row.Text, row.Bounds)).ToArray();
        var logical = rows.SelectMany(row => row.Source.Select(line => (row, line))).OrderBy(item => item.line.Index)
            .Select(item =>
            {
                if (item.row.SourceLines == 1 && item.line.Words.Length == 1)
                    return new BridgeLine(item.row.Text, item.line.Line.Area);
                var mapped = new Mapped();
                SourceWord? previous = null;
                foreach (var word in item.line.Words)
                {
                    if (previous is not null && !(CjkEnd(previous.Word.Text, true) && CjkEnd(word.Word.Text, false)))
                        mapped.Append(" ", Rectangle.Empty);
                    mapped.Append(word);
                    previous = word;
                }
                return new BridgeLine(mapped, item.line.Line.Area);
            }).ToArray();
        foreach (var order in new[] { physical, logical })
        {
            var text = new StringBuilder();
            var lines = new List<BridgeLine>();
            var starts = new List<int>();
            var labelText = new StringBuilder();
            var labelLines = new List<BridgeLine>();
            var labelStarts = new List<int>();
            foreach (var line in order)
            {
                token.ThrowIfCancellationRequested();
                // Keep recognized whitespace and a direct offset into each Mapped line.
                // The marker is optional only inside a standard label or before its assignment sign.
                if (line.Text.Length > 0)
                {
                    if (labelLines.Count > 0) labelText.Append('\0');
                    labelStarts.Add(labelText.Length);
                    labelLines.Add(line);
                    labelText.Append(line.Text.LabelText);
                }
                var chunk = line.Text.Text.AsSpan().Trim();
                if (chunk.IsEmpty) continue;
                if (text.Length > 0 && chunk[0] is not (>= '\u3000' and <= '\u9fff')) text.Append(' ');
                starts.Add(text.Length);
                lines.Add(line);
                text.Append(chunk);
            }
            bool isLogical = ReferenceEquals(order, logical);
            if (labelLines.Count > 1 || isLogical && labelLines.Count == 1)
                yield return new(labelText.ToString(), [.. labelLines], [.. labelStarts], true, isLogical);
            if (lines.Count > 1) yield return new(text.ToString(), [.. lines], [.. starts], false, isLogical);
        }
    }

    private static Rectangle UnionBounds(Rectangle first, Rectangle second) =>
        first.IsEmpty ? second : second.IsEmpty ? first : Rectangle.Union(first, second);

    private static bool CjkEnd(string text, bool end) => text.Length > 0 &&
        text[end ? text.Length - 1 : 0] is >= '\u3000' and <= '\u9fff';

    private sealed class Row(Mapped[] parts, Rectangle bounds, SourceLine[] source, FieldLabels labels)
    {
        public Mapped[] Parts { get; } = parts;
        public Rectangle Bounds { get; } = bounds;
        public SourceLine[] Source { get; } = source;
        public int SourceLines => Source.Length;
        public Mapped Text { get; } = Merge(parts);
        public int FirstSourceLine { get; } = source.Min(line => line.Index);
        public int LastSourceLine { get; } = source.Max(line => line.Index);
        private int? fieldEnd;
        private int OwnedFieldEnd()
        {
            string text = Text.Text;
            int start = text.Length - text.AsSpan().TrimStart().Length;
            var field = labels.StartAt(text, start);
            if (!field.Known) return 0;
            int end = start + field.Match.Length;
            if (Text.HasOrderConflict(start, end) || Text.HasUnmappedGlyph(start, end)) return 0;
            // Attribute the recognized assignment syntax. A quoted value can also be
            // attributed if it is complete within one source line. Detached fragments
            // elsewhere on this visual band still contribute their own evidence.
            int value = end;
            while (value < text.Length && char.IsWhiteSpace(text[value])) value++;
            if (value == text.Length) return end;
            char close = text[value] switch
            {
                '"' => '"', '\'' => '\'', '“' => '”', '‘' => '’', '「' => '」', '『' => '』', _ => '\0'
            };
            if (close == '\0') return end;
            for (int i = value + 1; i < text.Length; i++)
            {
                if (text[i] == '\\') { i++; continue; }
                if (text[i] != close) continue;
                if (i + 1 < text.Length && text[i + 1] == close) { i++; continue; }
                if (i + 1 < text.Length && !char.IsWhiteSpace(text[i + 1])) return end;
                return Text.Origins(start, i + 1 - start).Count == 1 &&
                    !Text.HasOrderConflict(start, i + 1) && !Text.HasUnmappedGlyph(start, i + 1) ? i + 1 : end;
            }
            return end;
        }
        private ExtentEvidence? symbols;
        private ExtentEvidence UnownedSymbols(int afterOrigin = -1) =>
            Text.Separators(afterOrigin, fieldEnd ??= OwnedFieldEnd());
        public ExtentEvidence Symbols => symbols ??= UnownedSymbols();
        public ExtentEvidence FollowingSymbols { get; set; }
        public ExtentEvidence DetachedFollowingSymbols { get; set; }
        public SymbolRow? EarlierSymbols { get; set; }

        public ExtentEvidence DetachedSymbols(bool structuredNext, int labelOrigin)
        {
            var result = structuredNext ? FollowingSymbols : DetachedFollowingSymbols;
            int examined = 0;
            for (var item = EarlierSymbols; item is not null && item.MaxOrigin > labelOrigin; item = item.Previous)
            {
                if (++examined > 64) return result.Merge(new ExtentEvidence(true, Rectangle.Empty));
                if (item.Band.LastSourceLine > labelOrigin)
                    result = result.Merge(item.Band.UnownedSymbols(labelOrigin));
            }
            return result;
        }
        public Row? NextVisual { get; set; }
        public Row? AfterVisualFlow { get; set; }
        public Row? EarlierBandReadLater { get; set; }
        public Row? Continuation { get; set; }
        public Rectangle FlowBounds { get; set; } = bounds;
        private static Mapped Merge(Mapped[] parts)
        {
            var merged = new Mapped();
            foreach (var part in parts)
            {
                if (merged.Length > 0) merged.Append("\t", Rectangle.Empty);
                merged.Append(part);
            }
            return merged;
        }
    }

    private sealed class Mapped
    {
        private readonly StringBuilder text = new();
        private readonly List<Rectangle> boxes = [];
        private readonly List<CharacterSource> positions = [];
        private string? cached;
        private Rectangle[]? suffixBounds;
        private int[]? precedingSourceWord;
        private int[]? precedingSymbolWord;
        public string Text => cached ??= text.ToString();
        public int Length => text.Length;

        public void Append(string value, Rectangle area, CharacterSource source = default)
        {
            cached = labelText = null;
            suffixBounds = null;
            precedingSourceWord = null;
            precedingSymbolWord = null;
            if (area.Width <= 0 || area.Height <= 0) area = Rectangle.Empty;
            text.Append(value);
            for (int i = 0; i < value.Length; i++)
            {
                boxes.Add(area);
                positions.Add(source with { Offset = i });
            }
        }

        public void Append(Mapped other)
        {
            cached = labelText = null;
            suffixBounds = null;
            precedingSourceWord = null;
            precedingSymbolWord = null;
            text.Append(other.Text);
            boxes.AddRange(other.boxes);
            positions.AddRange(other.positions);
        }

        public void Append(SourceWord source)
        {
            var word = source.Word;
            var glyphs = word.Glyphs;
            if (glyphs.Length > 0 && string.Concat(glyphs.Select(g => g.Text)) == word.Text)
                for (int i = 0; i < glyphs.Length; i++)
                    Append(Normalize(glyphs[i].Text), glyphs[i].Area, new CharacterSource(source, i));
            else
                Append(Normalize(word.Text), word.Area, new CharacterSource(source, -1));
        }

        private static string Normalize(string value) =>
            value.Normalize(NormalizationForm.FormKC).Replace('¥', '\\').Replace('∕', '/').Replace('−', '-');

        public Mapped JoinPunctuation(bool forAddress = false)
        {
            var result = new Mapped();
            string value = Text;
            const string punctuation = "@.\\%";
            for (int i = 0; i < Length; i++)
            {
                bool join = value[i] == ' ' && i > 0 && i + 1 < Length &&
                    (punctuation.Contains(value[i - 1]) || punctuation.Contains(value[i + 1]) ||
                        JoinSlash(i) || IsDetachedColon(i));
                if (!join) result.Append(value[i].ToString(), boxes[i], positions[i]);
            }
            return result;

            bool JoinSlash(int index)
            {
                int slash = value[index - 1] == '/' ? index - 1 : value[index + 1] == '/' ? index + 1 : -1;
                if (slash < 0) return false;
                if (!forAddress) return true;
                int next = slash + 1;
                while (next < value.Length && value[next] == ' ') next++;
                return next < value.Length && char.IsAsciiDigit(value[next]);
            }

            bool IsDetachedColon(int index)
            {
                int l = index - 1;
                int r = index + 1;
                while (l >= 0 && value[l] == ':') l--;
                while (r < value.Length && value[r] == ':') r++;
                bool left = l < index - 1 && (l < 0 || value[l] == ' ');
                bool right = r > index + 1 && (r == value.Length || value[r] == ' ');
                return left || right;
            }
        }

        public Rectangle Bounds(int start, int count)
        {
            Rectangle bounds = Rectangle.Empty;
            for (int i = start; i < start + count; i++)
                if (!boxes[i].IsEmpty) bounds = bounds.IsEmpty ? boxes[i] : Rectangle.Union(bounds, boxes[i]);
            return bounds;
        }

        public HashSet<int> Origins(int start, int count)
        {
            var result = new HashSet<int>();
            for (int i = start; i < start + count; i++)
                if (positions[i].Word is { } source) result.Add(source.Line);
            return result;
        }

        public CharacterSource SourceAt(int index) => positions[index];

        // Length and offsets stay identical to Text. A recognized NUL never denotes a boundary.
        public string LabelText => labelText ??= EncodeLabelText();
        private string? labelText;
        private string EncodeLabelText()
        {
            string original = Text;
            char[]? marked = null;
            for (int i = 0; i < original.Length; i++)
            {
                char c = original[i];
                if (positions[i].Word is null && char.IsWhiteSpace(c)) c = '\0';
                else if (c == '\0') c = '\u0001';
                else continue;
                (marked ??= original.ToCharArray())[i] = c;
            }
            return marked is null ? original : new string(marked);
        }

        public int OriginAt(int index) => positions[index].Word?.Line ?? -1;
        public int SourceWordAt(int index) => positions[index].Word?.Order ?? -1;

        public bool HasOrderConflict(int start, int end)
        {
            int latest = -1;
            int latestGlyph = -1;
            for (int i = start; i < end; i++)
            {
                var source = positions[i];
                if (source.Word is not { } word) continue;
                if (word.Order < latest || word.Order == latest && source.GlyphIndex < latestGlyph) return true;
                latest = word.Order;
                latestGlyph = source.GlyphIndex;
            }
            return false;
        }

        public ExtentEvidence ReorderedBefore(int end, int sourceWord, bool symbolsOnly)
        {
            if (end == 0 || sourceWord < 0) return default;
            if (precedingSourceWord is null || precedingSymbolWord is null)
            {
                precedingSourceWord = new int[Length];
                precedingSymbolWord = new int[Length];
                int latest = -1, latestSymbol = -1;
                string text = Text;
                for (int i = 0; i < Length; i++)
                {
                    int order = SourceWordAt(i);
                    latest = Math.Max(latest, order);
                    if (order > latestSymbol && IsDetachedSeparator(text, i)) latestSymbol = order;
                    precedingSourceWord[i] = latest;
                    precedingSymbolWord[i] = latestSymbol;
                }
            }
            if ((symbolsOnly ? precedingSymbolWord : precedingSourceWord)[end - 1] <= sourceWord) return default;
            var bounds = Rectangle.Empty;
            int start = Math.Max(0, end - MaxValueLength);
            for (int i = start; i < end; i++)
                if (SourceWordAt(i) > sourceWord && (!symbolsOnly || IsDetachedSeparator(Text, i)))
                    bounds = UnionBounds(bounds, boxes[i]);
            return new ExtentEvidence(true, bounds);
        }

        public ExtentEvidence Separators(int afterOrigin, int start)
        {
            var result = default(ExtentEvidence);
            for (int i = start; i < Length; i++)
                if (OriginAt(i) > afterOrigin && IsDetachedSeparator(Text, i))
                    result = result.Merge(new ExtentEvidence(true, boxes[i]));
            return result;
        }

        public bool HasUnmappedGlyph(int start, int end)
        {
            string value = Text;
            for (int i = start; i < end; i++)
                if (boxes[i].IsEmpty && !char.IsWhiteSpace(value[i])) return true;
            return false;
        }

        public Rectangle SuffixBounds(int start)
        {
            if (suffixBounds is null)
            {
                suffixBounds = new Rectangle[Length + 1];
                for (int i = Length - 1; i >= 0; i--)
                    suffixBounds[i] = UnionBounds(boxes[i], suffixBounds[i + 1]);
            }
            return suffixBounds[start];
        }

        public Rectangle[] Areas(int start, int count, HashSet<int>? included = null)
        {
            var ranges = new List<Rectangle>();
            Rectangle current = Rectangle.Empty;
            int currentOrigin = -1;
            for (int i = start; i < start + count; i++)
            {
                int origin = OriginAt(i);
                if (boxes[i].IsEmpty || included is not null && !included.Contains(origin)) continue;
                if (!current.IsEmpty && (boxes[i].Left - current.Right > Math.Max(6, current.Height / 2) ||
                    included is not null && currentOrigin != origin))
                {
                    ranges.Add(current);
                    current = Rectangle.Empty;
                }
                current = current.IsEmpty ? boxes[i] : Rectangle.Union(current, boxes[i]);
                currentOrigin = origin;
            }
            if (!current.IsEmpty) ranges.Add(current);
            return ranges.ToArray();
        }
    }

    private static (Category, int)? Address(string input, Category category)
    {
        var pieces = input.Split('/');
        string address = pieces[0];
        // Windows' parser also accepts abbreviated, octal and non-dotted IPv4 forms.
        if (category == Category.IPv4)
        {
            var octets = address.Split('.');
            if (octets.Length != 4 || octets.Any(x => x.Length > 1 && x[0] == '0' || !byte.TryParse(x, out _)))
                return null;
        }

        int scope = address.IndexOf('%');
        if (scope >= 0) address = address[..scope];
        if (!IPAddress.TryParse(address, out var ip) || ip.AddressFamily !=
            (category == Category.IPv4 ? AddressFamily.InterNetwork : AddressFamily.InterNetworkV6)) return null;
        if (pieces.Length == 1) return (category, input.Length);
        int max = category == Category.IPv4 ? 32 : 128;
        return int.TryParse(pieces[1], NumberStyles.None, CultureInfo.InvariantCulture, out int prefix) && prefix <= max
            ? (Category.Cidr, input.Length) : (category, pieces[0].Length);
    }

    private static string Digits(string value) => string.Concat(value.Where(c => c is >= '0' and <= '9'));

    private static (Category, int)? Card(string value, Category category)
    {
        string digits = Digits(value);
        if (digits.Length is < 13 or > 19 || digits.All(x => x == digits[0])) return null;
        int sum = 0;
        for (int i = digits.Length - 1, mul = 1; i >= 0; i--, mul = 3 - mul)
        {
            int n = (digits[i] - '0') * mul;
            sum += n > 9 ? n - 9 : n;
        }
        return sum % 10 == 0 ? (category, value.Length) : null;
    }

    private static (Category, int)? Phone(string value, Category category)
    {
        string digits = Digits(value);
        if (digits.Length is < 8 or > 15 || digits.All(d => d == digits[0]) ||
            Card(value, Category.Card) is not null || !value.StartsWith('+') &&
                !value.Contains('-') && !value.Contains('(') && !value.Contains(' ') &&
                !(digits.StartsWith('0') && digits.Length is 10 or 11)) return null;
        return (category, value.Length);
    }

    private static (Category, int)? TrimPath(string value, Category category)
    {
        var nextLabel = FieldBoundary.Match(value);
        if (nextLabel.Success) value = value[..nextLabel.Index];
        return (category, value.TrimEnd(' ', '.', ',', ';', '、', '。').Length);
    }
}
