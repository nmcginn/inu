using System.Globalization;
using System.Text;
using Inu.Core.Collections.Yaml;

namespace Inu.Core.Collections.OpenCollection;

/// <summary>
/// Changes to a request file that already exists, made to its text rather than by writing the
/// file again, so everything else in it stays exactly as it was: comments, quoting, flow style, line
/// endings, and blocks INU doesn't understand (PLAN §4.7, decisions 95 and 117). Only the value that
/// changes is written, as Bruno's writer would write it (<see cref="YamlScalarWriter"/>); a key the
/// file doesn't have is added where Bruno puts it.
/// </summary>
internal static class OpenCollectionEdits
{
    /// <summary>What ends a plain value early inside a flow collection, or can't be in one.</summary>
    private static readonly System.Buffers.SearchValues<char> FlowBreaking = System.Buffers.SearchValues.Create(",[]{}\n");

    /// <summary>
    /// <paramref name="document"/>'s text with <c>info.name</c> and <c>info.seq</c> set, each only
    /// when given, or why the file's shape doesn't allow it.
    /// </summary>
    public static (string? Text, string? Error) SetInfo(YamlDocument document, string? name, int? seq)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.Root is not YamlMapping root || root["info"] is not YamlMapping info)
        {
            return (null, "it has no info: block to change.");
        }

        var edits = new TextEdits(document.Source);
        if (name is not null)
        {
            edits.SetScalar(info, "name", name, after: []);
        }

        if (seq is { } number)
        {
            edits.SetRaw(info, "seq", number.ToString(CultureInfo.InvariantCulture), after: ["type", "name"]);
        }

        return edits.Apply() is { } text ? (text, null) : (null, Overlap);
    }

    /// <summary>
    /// <paramref name="document"/>'s text with what a collection tab edits (decision 105) changed
    /// from <paramref name="before"/> to <paramref name="after"/>: only the parts that differ, each
    /// in place, rows kept, changed, removed, or added one at a time. Or why the file's shape
    /// doesn't allow it.
    /// </summary>
    public static (string? Text, string? Error) SetContent(YamlDocument document, CollectionRequestKind kind, CollectionRequestContent before, CollectionRequestContent after)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        if (document.Root is not YamlMapping root)
        {
            return (null, "it isn't a set of 'key: value' blocks.");
        }

        var edits = new TextEdits(document.Source);
        var blockKey = kind == CollectionRequestKind.GraphQL ? "graphql" : "http";
        var requestChanged = before.Method != after.Method || before.Url != after.Url
            || !before.Headers.SequenceEqual(after.Headers) || !before.Params.SequenceEqual(after.Params) || before.Body != after.Body
            || before.Auth != after.Auth;
        if (requestChanged)
        {
            if (root[blockKey] is not YamlMapping block)
            {
                return (null, $"it has no {blockKey}: block to save the request into.");
            }

            if (before.Method != after.Method)
            {
                edits.SetScalar(block, "method", after.Method, after: []);
            }

            if (before.Url != after.Url)
            {
                edits.SetScalar(block, "url", after.Url, after: ["method"]);
            }

            if (!before.Headers.SequenceEqual(after.Headers))
            {
                edits.SetRows(block, "headers", [.. before.Headers.Select(Row.Of)], [.. after.Headers.Select(Row.Of)], after: ["url", "method"]);
            }

            if (!before.Params.SequenceEqual(after.Params))
            {
                edits.SetRows(block, "params", [.. before.Params.Select(Row.Of)], [.. after.Params.Select(Row.Of)], after: ["headers", "url", "method"]);
            }

            if (before.Body != after.Body && edits.SetBody(block, before.Body, after.Body) is { } bodyError)
            {
                return (null, bodyError);
            }

            if (before.Auth != after.Auth)
            {
                edits.SetAuth(block, before.Auth, after.Auth);
            }
        }

        if (before.Settings != after.Settings)
        {
            edits.SetSettings(root, before.Settings, after.Settings);
        }

        return edits.Apply() is { } text ? (text, null) : (null, Overlap);
    }

    private const string Overlap = "two of INU's changes to it would overlap. This is a bug in INU; please report it with the file.";

    /// <summary>A header, parameter, or form field, as one item of its list in the file.</summary>
    private sealed record Row(string Name, string Value, bool Enabled, string? Type)
    {
        public static Row Of(CollectionHeader header) => new(header.Name, header.Value, header.Enabled, null);

        public static Row Of(CollectionParam parameter) => new(parameter.Name, parameter.Value, parameter.Enabled, parameter.Kind == CollectionParamKind.Path ? "path" : "query");

        public static Row Of(CollectionFormField field) => new(field.Name, field.Value, field.Enabled, null);
    }

    /// <summary>
    /// Replacements in one source text, by offset, applied together. Inserts at one offset land in
    /// the order they were asked for, and after anything removed there.
    /// </summary>
    private sealed class TextEdits(string source)
    {
        private readonly List<(int Offset, int Length, string Text, int Order)> _edits = [];
        private readonly string _lineEnding = source.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

        public string Source => source;

        public void Replace(int offset, int length, string text) => _edits.Add((offset, length, text, _edits.Count));

        public void Insert(int offset, string text) => Replace(offset, 0, text);

        /// <summary>The whole text with every edit made, or <c>null</c> when two would overlap.</summary>
        public string? Apply() => ApplyWithin(0, source.Length);

        /// <summary><paramref name="start"/> to <paramref name="end"/> of the text with the edits there made.</summary>
        public string? ApplyWithin(int start, int end)
        {
            var ordered = _edits.Where(e => e.Offset >= start && e.Offset + e.Length <= end)
                .OrderBy(e => e.Offset).ThenBy(e => e.Length == 0 ? 1 : 0).ThenBy(e => e.Order).ToList();
            var text = new StringBuilder();
            var at = start;
            foreach (var (offset, length, replacement, _) in ordered)
            {
                if (offset < at)
                {
                    return null;
                }

                text.Append(source, at, offset - at).Append(LineEndings(replacement));
                at = offset + length;
            }

            return text.Append(source, at, end - at).ToString();
        }

        /// <summary>Written text uses the file's own line endings.</summary>
        private string LineEndings(string text) =>
            _lineEnding == "\n" ? text : text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal);

        /// <summary>A string value under <paramref name="key"/>, as Bruno writes it, safe in a flow mapping too.</summary>
        public void SetScalar(YamlMapping mapping, string key, string value, string[] after) =>
            SetRaw(mapping, key, WriteString(value, mapping), after);

        /// <summary>
        /// <paramref name="value"/>, already YAML, as the value under <paramref name="key"/>: in place
        /// of the one there, or as a new entry after the first of <paramref name="after"/> the mapping
        /// has (first in it when none is).
        /// </summary>
        public void SetRaw(YamlMapping mapping, string key, string value, string[] after)
        {
            if (mapping.Find(key) is { } entry)
            {
                ReplaceValue(entry.Value, value);
                return;
            }

            InsertEntry(mapping, key, " " + value, value, after);
        }

        /// <summary>
        /// <paramref name="node"/>'s text replaced by <paramref name="value"/>. The blank lines after
        /// it are laid out again: a <c>|+</c> block's trailing blank lines are part of its text, so
        /// one can't be followed by a blank line, and Bruno puts a blank line before each top-level
        /// block unless the line before is already blank. A file that didn't follow that rule keeps
        /// its own spacing.
        /// </summary>
        private void ReplaceValue(YamlNode node, string value)
        {
            var start = node.Start.Offset;
            var contentEnd = node.EndOffset;
            while (contentEnd > start && source[contentEnd - 1] is '\n' or '\r')
            {
                contentEnd--;
            }

            // An empty value (key:) sits right after the colon.
            if (start == contentEnd && node is YamlScalar { IsNull: true })
            {
                Insert(start, " " + value);
                return;
            }

            // A block, before or after, takes the rest of its line and the blank lines after it, unless
            // more follows on the line (a comment, a comma). Anything else is replaced where it stands.
            var block = value.StartsWith('|') || node is YamlScalar { Style: YamlScalarStyle.Literal or YamlScalarStyle.Folded };
            var end = contentEnd;
            var lineBreaks = 0;
            for (var at = contentEnd; block && at < source.Length && source[at] is ' ' or '\t' or '\r' or '\n'; at++)
            {
                if (source[at] == '\n')
                {
                    lineBreaks++;
                    end = at + 1;
                }
            }

            if (lineBreaks == 0)
            {
                Replace(start, contentEnd - start, value);
                return;
            }

            var oldBlank = node is YamlScalar { Style: YamlScalarStyle.Literal or YamlScalarStyle.Folded } scalar ? Math.Max(0, TrailingLineBreaks(scalar.Value) - 1) : 0;
            var newBlank = value.StartsWith('|') ? value.Length - value.TrimEnd('\n').Length : 0;
            var separators = Math.Max(0, lineBreaks - 1 - oldBlank);
            var topLevel = end < source.Length && source[end] is not (' ' or '\t' or '#') && !source.AsSpan(end).StartsWith("...");
            if (newBlank > 0)
            {
                separators = 0;
            }
            else if (topLevel && separators == (oldBlank > 0 ? 0 : 1))
            {
                separators = 1;
            }

            Replace(start, end - start, value + new string('\n', 1 + separators));
        }

        private static int TrailingLineBreaks(string text) => text.Length - text.TrimEnd('\n').Length;

        /// <summary>
        /// A new entry. <paramref name="blockValue"/> follows <c>key:</c> in a block mapping, starting
        /// with a space or a line break and with no final line break; <paramref name="flowValue"/>
        /// follows <c>key: </c> in a flow mapping.
        /// </summary>
        public void InsertEntry(YamlMapping mapping, string key, string blockValue, string flowValue, string[] after)
        {
            var previous = after.Select(mapping.Find).FirstOrDefault(e => e is not null);
            if (mapping.IsFlow)
            {
                if (previous is not null)
                {
                    Insert(End(previous), $", {key}: {flowValue}");
                }
                else if (mapping.Entries.Count > 0)
                {
                    Insert(mapping.Entries[0].Key.Start.Offset, $"{key}: {flowValue}, ");
                }
                else
                {
                    Insert(mapping.Start.Offset + 1, $" {key}: {flowValue} ");
                }

                return;
            }

            var indent = Indent(mapping);
            if (previous is null)
            {
                // A line of its own before the first key.
                var first = mapping.Entries[0].Key;
                InsertLines(first.Start.Offset - (first.Start.Column - 1), $"{indent}{key}:{blockValue}");
                return;
            }

            InsertLines(LineEndAfter(End(previous)), $"{indent}{key}:{blockValue}");
        }

        /// <summary>
        /// Whole lines at a line's start. At the end of a file with no final line break, they go on
        /// a line of their own and the file still ends without one.
        /// </summary>
        private void InsertLines(int offset, string lines)
        {
            lines = lines.TrimEnd('\n');
            Insert(offset, offset == source.Length && !EndsWithLineBreak() ? "\n" + lines : lines + "\n");
        }

        /// <summary>Takes out <paramref name="entry"/>: its lines in a block mapping, or it and a comma in a flow one.</summary>
        public void RemoveEntry(YamlMapping mapping, YamlEntry entry)
        {
            var index = mapping.Entries.ToList().IndexOf(entry);
            var next = index + 1 < mapping.Entries.Count ? mapping.Entries[index + 1] : null;
            if (mapping.IsFlow)
            {
                if (index > 0)
                {
                    Remove(End(mapping.Entries[index - 1]), End(entry));
                }
                else
                {
                    Remove(entry.Key.Start.Offset, next?.Key.Start.Offset ?? End(entry));
                }

                return;
            }

            var lineStart = LineStart(entry.Key.Start.Offset);
            if (source.AsSpan(lineStart, entry.Key.Start.Offset - lineStart).Trim(' ').Length > 0 && next is not null)
            {
                // The first key of a list item ("- name: x"): the next key moves up beside the dash.
                Remove(entry.Key.Start.Offset, next.Key.Start.Offset);
                return;
            }

            Remove(lineStart, LineEndAfter(End(entry)));
        }

        /// <summary>
        /// A list of rows (<c>headers</c>, <c>params</c>, a form's <c>data</c>) changed from
        /// <paramref name="before"/> to <paramref name="now"/>. Rows that read the same are left as
        /// written; between them, a changed row is changed in place, so keys INU doesn't know in it
        /// stay, and rows added or removed are added or removed on their own.
        /// </summary>
        public void SetRows(YamlMapping mapping, string key, IReadOnlyList<Row> before, IReadOnlyList<Row> now, string[] after)
        {
            var entry = mapping.Find(key);
            if (now.Count == 0)
            {
                if (entry is not null)
                {
                    RemoveEntry(mapping, entry);
                }

                return;
            }

            if (entry?.Value is not YamlSequence { Items.Count: > 0 } sequence || sequence.Items.Count != before.Count || sequence.Items.Any(i => i is not YamlMapping))
            {
                // Absent, empty, or not the list that was read: written whole, as Bruno writes it.
                var block = new StringBuilder();
                foreach (var row in now)
                {
                    OpenCollectionWriter.AppendRow(block, ChildIndent(mapping), row.Name, row.Value, row.Type, row.Enabled);
                }

                var flow = "[" + string.Join(", ", now.Select(FlowRow)) + "]";
                if (entry is null)
                {
                    InsertEntry(mapping, key, "\n" + block.ToString().TrimEnd('\n'), flow, after);
                }
                else if (mapping.IsFlow)
                {
                    Replace(entry.Value.Start.Offset, entry.Value.EndOffset - entry.Value.Start.Offset, flow);
                }
                else
                {
                    var start = LineStart(entry.Key.Start.Offset);
                    Replace(start, LineEndAfter(End(entry)) - start, $"{Indent(mapping)}{key}:\n{block}");
                }

                return;
            }

            var items = sequence.Items.Cast<YamlMapping>().ToList();
            var steps = RowAlignment.Align(before, now);
            if (sequence.IsFlow)
            {
                SetFlowRows(sequence, items, before, now, steps);
                return;
            }

            var dashes = items.Select(DashLineStart).ToList();
            var dashIndent = source[dashes[0]..DashOffset(items[0])];
            int ItemEnd(int index) => index + 1 < items.Count ? dashes[index + 1] : LineEndAfter(items[index].EndOffset);

            var insertAt = dashes[0];
            foreach (var (from, to) in steps)
            {
                if (from is { } old)
                {
                    if (to is { } row)
                    {
                        SetRowFields(items[old], before[old], now[row]);
                    }
                    else
                    {
                        Remove(dashes[old], ItemEnd(old));
                    }

                    insertAt = ItemEnd(old);
                    continue;
                }

                var text = new StringBuilder();
                var added = now[to!.Value];
                OpenCollectionWriter.AppendRow(text, dashIndent, added.Name, added.Value, added.Type, added.Enabled);
                InsertLines(insertAt, text.ToString());
            }
        }

        /// <summary>
        /// A flow list (<c>[ {…}, {…} ]</c>) changed in place, as a block list is: its line breaks and
        /// comments between items stay, a run of removed items goes with the separator before it (or
        /// after it, at the start), and an added item takes the separator the list already uses.
        /// </summary>
        private void SetFlowRows(YamlSequence sequence, List<YamlMapping> items, IReadOnlyList<Row> before, IReadOnlyList<Row> now, List<(int? From, int? To)> steps)
        {
            if (!steps.Any(s => s.From is not null && s.To is not null))
            {
                // Nothing kept to lay the rest out around: the list is written again.
                Replace(sequence.Start.Offset, sequence.EndOffset - sequence.Start.Offset, "[" + string.Join(", ", now.Select(FlowRow)) + "]");
                return;
            }

            var separator = items.Count > 1 ? source[items[0].EndOffset..items[1].Start.Offset] : ", ";
            var removed = new bool[items.Count];
            var anchor = -1;
            foreach (var (from, to) in steps)
            {
                if (from is { } old)
                {
                    if (to is { } row)
                    {
                        SetRowFields(items[old], before[old], now[row]);
                        anchor = old;
                    }
                    else
                    {
                        removed[old] = true;
                    }

                    continue;
                }

                var added = FlowRow(now[to!.Value]);
                if (anchor >= 0)
                {
                    Insert(items[anchor].EndOffset, separator + added);
                }
                else
                {
                    Insert(items[0].Start.Offset, added + separator);
                }
            }

            for (var first = 0; first < items.Count; first++)
            {
                if (!removed[first])
                {
                    continue;
                }

                var last = first;
                while (last + 1 < items.Count && removed[last + 1])
                {
                    last++;
                }

                // A run of removed items, with the separator before it, or the one after it at the start.
                if (first > 0)
                {
                    Remove(items[first - 1].EndOffset, items[last].EndOffset);
                }
                else
                {
                    Remove(items[0].Start.Offset, items[last + 1].Start.Offset);
                }

                first = last;
            }
        }

        /// <summary>One row's name, value, type, and whether it's disabled, each changed in place only when it differs.</summary>
        private void SetRowFields(YamlMapping item, Row before, Row now)
        {
            if (before.Name != now.Name)
            {
                SetScalar(item, "name", now.Name, after: []);
            }

            if (before.Value != now.Value)
            {
                SetScalar(item, "value", now.Value, after: ["name"]);
            }

            if (before.Type != now.Type && now.Type is not null)
            {
                SetRaw(item, "type", now.Type, after: ["value", "name"]);
            }

            if (before.Enabled != now.Enabled)
            {
                // Bruno writes disabled: true only for a disabled row.
                if (now.Enabled && item.Find("disabled") is { } disabled)
                {
                    RemoveEntry(item, disabled);
                }
                else
                {
                    SetRaw(item, "disabled", now.Enabled ? "false" : "true", after: [item.Entries[^1].Key.Value]);
                }
            }
        }

        /// <summary>
        /// The body changed: its text, its fields, or a GraphQL query and variables changed in place
        /// when it keeps its type; otherwise the whole <c>body:</c> written as Bruno writes it.
        /// </summary>
        public string? SetBody(YamlMapping block, CollectionBody before, CollectionBody now)
        {
            var entry = block.Find("body");

            // stringifyGraphQLRequest writes the query and the variables only when each has text,
            // and no body at all when neither has.
            if (now.Kind == CollectionBodyKind.None || IsEmptyGraphQL(now))
            {
                if (entry is not null)
                {
                    RemoveEntry(block, entry);
                }

                return null;
            }

            if (now.Kind is CollectionBodyKind.MultipartForm)
            {
                return "INU can't write a multipart form body yet. Choose another body type, or edit the body in Bruno.";
            }

            if (entry?.Value is YamlMapping body && before.Kind == now.Kind)
            {
                switch (now.Kind)
                {
                    case CollectionBodyKind.GraphQL:
                        SetGraphQLText(body, "query", before.GraphQLQuery, now.GraphQLQuery, after: []);
                        SetGraphQLText(body, "variables", before.GraphQLVariables, now.GraphQLVariables, after: ["query"]);
                        return null;
                    case CollectionBodyKind.FormUrlEncoded:
                        SetRows(body, "data", [.. before.Fields.Select(Row.Of)], [.. now.Fields.Select(Row.Of)], after: ["type"]);
                        return null;
                    case CollectionBodyKind.File:
                        break;
                    default:
                        SetScalar(body, "data", now.Data, after: ["type"]);
                        return null;
                }
            }

            var written = new StringBuilder();
            OpenCollectionWriter.AppendBody(written, Indent(block), now);
            var text = written.ToString();
            var flow = FlowBody(now);
            if (entry is null)
            {
                InsertEntry(block, "body", text[(text.IndexOf(':', StringComparison.Ordinal) + 1)..].TrimEnd('\n'), flow, after: ["params", "headers", "url", "method"]);
            }
            else if (block.IsFlow)
            {
                Replace(entry.Value.Start.Offset, entry.Value.EndOffset - entry.Value.Start.Offset, flow);
            }
            else
            {
                var start = LineStart(entry.Key.Start.Offset);
                Replace(start, LineEndAfter(End(entry)) - start, text);
            }

            return null;
        }

        /// <summary>A GraphQL body's query or variables changed in place, or taken out when emptied, as Bruno leaves an empty one out.</summary>
        private void SetGraphQLText(YamlMapping body, string key, string before, string now, string[] after)
        {
            if (before == now)
            {
                return;
            }

            if (now.Length > 0)
            {
                SetScalar(body, key, now, after);
            }
            else if (body.Find(key) is { } entry)
            {
                RemoveEntry(body, entry);
            }
        }

        /// <summary>
        /// The request's auth (decision 135). The same mode's fields are changed in place, each only
        /// when it differs, so keys INU doesn't know in it stay; another mode is written whole, as
        /// filestore writes it, after the body (Bruno's key order); none takes the key out, as
        /// Bruno leaves it out. An empty field is written <c>""</c>, as Bruno writes a field once
        /// it's been typed in and cleared; both read back as no value.
        /// </summary>
        public void SetAuth(YamlMapping block, CollectionAuth before, CollectionAuth now)
        {
            var entry = block.Find("auth");
            var preceding = AuthAfter.Select(block.Find).FirstOrDefault(e => e is not null);
            if (now.IsNone)
            {
                if (entry is null)
                {
                    return;
                }

                if (!block.IsFlow && preceding is not null && EndsInKeptBlankLines(preceding.Value))
                {
                    // After a |+ block, the blank line before the next top-level key was there only for
                    // this entry: with it gone, it would be read as part of the block's text.
                    var start = LineStart(entry.Key.Start.Offset);
                    var end = LineEndAfter(End(entry));
                    if (BlankLineEnd(end) is { } blankEnd && TopLevelAt(blankEnd))
                    {
                        end = blankEnd;
                    }

                    Remove(start, end);
                    return;
                }

                RemoveEntry(block, entry);
                return;
            }

            if (before.Mode == now.Mode && !now.IsInherit && entry?.Value is YamlMapping auth
                && auth["type"] is YamlScalar type && type.AsBrunoString() == now.Mode)
            {
                var previous = new List<string> { "type" };
                var old = CollectionAuthModes.Fields(before);
                var fields = CollectionAuthModes.Fields(now);
                for (var i = 0; i < fields.Count; i++)
                {
                    var (key, value) = fields[i];
                    if (old[i].Value != value)
                    {
                        if (key == "placement")
                        {
                            if (OpenCollectionWriter.YamlPlacement(value) is { } placement)
                            {
                                SetRaw(auth, key, placement, after: [.. Enumerable.Reverse(previous)]);
                            }
                            else if (auth.Find(key) is { } placementEntry)
                            {
                                RemoveEntry(auth, placementEntry);
                            }
                        }
                        else
                        {
                            SetScalar(auth, key, value, after: [.. Enumerable.Reverse(previous)]);
                        }
                    }

                    previous.Add(key);
                }

                return;
            }

            var written = new StringBuilder();
            OpenCollectionWriter.AppendAuth(written, Indent(block), now);
            var text = written.ToString();
            var flow = FlowAuth(now);
            if (entry is null && !block.IsFlow && preceding is not null && EndsInKeptBlankLines(preceding.Value))
            {
                // A |+ block's trailing blank lines are its text: the entry goes after them, and the
                // next top-level key gets the blank line Bruno puts before it.
                var at = LineEndAfter(End(preceding));
                while (BlankLineEnd(at) is { } blankEnd)
                {
                    at = blankEnd;
                }

                Insert(at, at == source.Length && !EndsWithLineBreak() ? "\n" + text.TrimEnd('\n') : text + (TopLevelAt(at) ? "\n" : ""));
            }
            else if (entry is null)
            {
                InsertEntry(block, "auth", text[(text.IndexOf(':', StringComparison.Ordinal) + 1)..].TrimEnd('\n'), flow, after: AuthAfter);
            }
            else if (block.IsFlow)
            {
                Replace(entry.Value.Start.Offset, entry.Value.EndOffset - entry.Value.Start.Offset, flow);
            }
            else
            {
                var start = LineStart(entry.Key.Start.Offset);
                Replace(start, LineEndAfter(End(entry)) - start, text);
            }
        }

        /// <summary>The keys Bruno writes before <c>auth</c>, nearest first.</summary>
        private static readonly string[] AuthAfter = ["body", "params", "headers", "url", "method"];

        /// <summary>The timeout, following redirects, and the redirect ceiling, each set only when it changed, in Bruno's order.</summary>
        public void SetSettings(YamlMapping root, CollectionRequestSettings before, CollectionRequestSettings now)
        {
            var changes = new List<(string Key, string Value)>();
            if (before.TimeoutMs != now.TimeoutMs)
            {
                changes.Add(("timeout", (now.TimeoutMs ?? 0).ToString(CultureInfo.InvariantCulture)));
            }

            if (before.FollowRedirects != now.FollowRedirects)
            {
                changes.Add(("followRedirects", now.FollowRedirects ? "true" : "false"));
            }

            if (before.MaxRedirects != now.MaxRedirects)
            {
                changes.Add(("maxRedirects", (now.MaxRedirects ?? CollectionRequestPreparer.BrunoMaxRedirects).ToString(CultureInfo.InvariantCulture)));
            }

            if (root["settings"] is YamlMapping settings)
            {
                foreach (var (key, value) in changes)
                {
                    string[] after = key switch
                    {
                        "timeout" => ["encodeUrl"],
                        "followRedirects" => ["timeout", "encodeUrl"],
                        _ => ["followRedirects", "timeout", "encodeUrl"],
                    };
                    SetRaw(settings, key, value, after);
                }

                return;
            }

            // No settings: block (only a hand-written file lacks one): one after the last block, as Bruno lays them out.
            var block = new StringBuilder();
            if (root.IsFlow)
            {
                InsertEntry(root, "settings", "", "{ " + string.Join(", ", changes.Select(c => $"{c.Key}: {c.Value}")) + " }", after: [root.Entries[^1].Key.Value]);
                return;
            }

            block.Append("\nsettings:\n");
            foreach (var (key, value) in changes)
            {
                block.Append("  ").Append(key).Append(": ").Append(value).Append('\n');
            }

            InsertLines(LineEndAfter(End(root.Entries[^1])), block.ToString());
        }

        private void Remove(int start, int end) => Replace(start, end - start, "");

        /// <summary>Whether <paramref name="node"/> ends in a <c>|+</c> or <c>&gt;+</c> block whose text ends in blank lines.</summary>
        private static bool EndsInKeptBlankLines(YamlNode node) => node switch
        {
            YamlScalar { Style: YamlScalarStyle.Literal or YamlScalarStyle.Folded } scalar => TrailingLineBreaks(scalar.Value) >= 2,
            YamlMapping { Entries.Count: > 0 } mapping => EndsInKeptBlankLines(mapping.Entries[^1].Value),
            YamlSequence { Items.Count: > 0 } sequence => EndsInKeptBlankLines(sequence.Items[^1]),
            _ => false,
        };

        /// <summary>When the line at <paramref name="offset"/> is blank, where it ends, after its line break.</summary>
        private int? BlankLineEnd(int offset)
        {
            var at = offset;
            while (at < source.Length && source[at] is ' ' or '\t' or '\r')
            {
                at++;
            }

            return at < source.Length && source[at] == '\n' ? at + 1 : null;
        }

        /// <summary>Whether a top-level key starts at <paramref name="offset"/>.</summary>
        private bool TopLevelAt(int offset) =>
            offset < source.Length && source[offset] is not (' ' or '\t' or '#' or '\r' or '\n') && !source.AsSpan(offset).StartsWith("...");

        private static int End(YamlEntry entry) => Math.Max(entry.Value.EndOffset, entry.Key.EndOffset);

        private bool EndsWithLineBreak() => source.Length > 0 && source[^1] == '\n';

        private int LineStart(int offset) => offset == 0 ? 0 : source.LastIndexOf('\n', offset - 1) + 1;

        /// <summary>Where the line <paramref name="end"/> is on ends, after its line break; at once if <paramref name="end"/> is a line's start.</summary>
        private int LineEndAfter(int end)
        {
            if (end > 0 && source[end - 1] == '\n')
            {
                return end;
            }

            var lineBreak = source.IndexOf('\n', end);
            return lineBreak < 0 ? source.Length : lineBreak + 1;
        }

        /// <summary>The <c>-</c> of a block sequence's item, which may be on a line before the item's first key.</summary>
        private int DashOffset(YamlNode item)
        {
            var at = item.Start.Offset - 1;
            while (at >= 0 && source[at] is ' ' or '\t' or '\r' or '\n')
            {
                at--;
            }

            return at;
        }

        private int DashLineStart(YamlNode item) => LineStart(DashOffset(item));

        /// <summary>The spaces before a block mapping's keys.</summary>
        private static string Indent(YamlMapping mapping) => new(' ', mapping.Entries.Count > 0 ? mapping.Entries[0].Key.Start.Column - 1 : 0);

        /// <summary>The indentation of a value nested under one of the mapping's keys, as Bruno nests them.</summary>
        private static string ChildIndent(YamlMapping mapping) => Indent(mapping) + "  ";
    }

    /// <summary>A single-line string for a value of <paramref name="parent"/>, as Bruno writes it, safe in a flow mapping too.</summary>
    private static string WriteString(string value, YamlMapping parent)
    {
        var key = parent.Entries.Count > 0 ? parent.Entries[0].Key : null;
        var indent = new string(' ', (key?.Start.Column ?? 1) + 1);
        var written = YamlScalarWriter.Write(value, indent);
        if (!parent.IsFlow || written.StartsWith('"') || (written.StartsWith('\'') && !written.Contains('\n', StringComparison.Ordinal))
            || (written.AsSpan().IndexOfAny(FlowBreaking) < 0 && !written.StartsWith('|')))
        {
            return written;
        }

        // Plain text with a flow indicator would end the value early inside { }, and a block can't
        // be in one at all: double quotes, which hold anything.
        return FlowString(value);
    }

    /// <summary><paramref name="value"/> in double quotes, every character YAML would read otherwise escaped.</summary>
    private static string FlowString(string value)
    {
        var text = new StringBuilder("\"");
        foreach (var c in value)
        {
            text.Append(c switch
            {
                '\\' => "\\\\",
                '"' => "\\\"",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                _ when char.IsControl(c) || char.IsSurrogate(c) || c is '\u2028' or '\u2029' or '\ufeff' => $"\\u{(int)c:x4}",
                _ => c.ToString(),
            });
        }

        return text.Append('"').ToString();
    }

    private static string FlowRow(Row row) =>
        $"{{ name: {FlowString(row.Name)}, value: {FlowString(row.Value)}{(row.Type is { } type ? $", type: {type}" : "")}{(row.Enabled ? "" : ", disabled: true")} }}";

    private static bool IsEmptyGraphQL(CollectionBody body) =>
        body.Kind == CollectionBodyKind.GraphQL && body.GraphQLQuery.Length == 0 && body.GraphQLVariables.Length == 0;

    private static string FlowBody(CollectionBody body) => body.Kind switch
    {
        CollectionBodyKind.GraphQL => $"{{ {string.Join(", ", new[] { ("query", body.GraphQLQuery), ("variables", body.GraphQLVariables) }.Where(p => p.Item2.Length > 0).Select(p => $"{p.Item1}: {FlowString(p.Item2)}"))} }}",
        CollectionBodyKind.FormUrlEncoded => body.Fields.Count == 0
            ? "{ type: form-urlencoded }"
            : $"{{ type: form-urlencoded, data: [{string.Join(", ", body.Fields.Select(f => FlowRow(Row.Of(f))))}] }}",
        CollectionBodyKind.File => $"{{ type: file, data: [{string.Join(", ", body.Files.Select(f => $"{{ filePath: {FlowString(f.FilePath)}, contentType: {FlowString(f.ContentType)}, selected: {(f.Selected ? "true" : "false")} }}"))}] }}",
        _ => $"{{ type: {BodyType(body.Kind)}, data: {FlowString(body.Data)} }}",
    };

    private static string FlowAuth(CollectionAuth auth)
    {
        if (auth.IsInherit)
        {
            return "inherit";
        }

        var fields = CollectionAuthModes.Fields(auth)
            .Select(f => f.Key == "placement"
                ? OpenCollectionWriter.YamlPlacement(f.Value) is { } placement ? $"placement: {placement}" : null
                : $"{f.Key}: {FlowString(f.Value)}")
            .OfType<string>();
        return $"{{ type: {auth.Mode}{string.Concat(fields.Select(f => ", " + f))} }}";
    }

    private static string BodyType(CollectionBodyKind kind) => kind switch
    {
        CollectionBodyKind.Json => "json",
        CollectionBodyKind.Xml => "xml",
        CollectionBodyKind.Sparql => "sparql",
        _ => "text",
    };
}
