using System.Globalization;
using System.Text;

namespace Inu.Core.Collections.Bru;

/// <summary>
/// Changes to a <c>.bru</c> request file that already exists, made to its text rather than by
/// writing the file again (M23, decision 121), as <see cref="OpenCollection.OpenCollectionEdits"/>
/// does for YAML (decisions 95, 117): a value is replaced where it is, a row is changed, added, or
/// removed on its own lines, a body's text block is replaced whole, and a block the file lacks is
/// added where <c>jsonToBru</c> puts it. Everything INU doesn't change (annotations, spacing,
/// blocks INU doesn't read, names Bruno never uses, line endings) stays byte for byte. What is
/// written is written as <see cref="BruWriter"/> writes it.
/// </summary>
internal static class BruEdits
{
    private static readonly HashSet<string> MethodBlocks = ["get", "post", "put", "delete", "patch", "options", "head", "connect", "trace", "http"];

    /// <summary>
    /// The order <c>jsonToBru</c> writes blocks in, so a block the file lacks goes before the first
    /// one Bruno writes after it. A name not here (an example) counts as last.
    /// </summary>
    private static readonly string[] BlockOrder =
    [
        "meta", "method", "grpc", "ws", "params:query", "params:path", "headers", "metadata", "auth:",
        "body:json", "body:text", "body:xml", "body:sparql", "body:form-urlencoded", "body:multipart-form", "body:file",
        "body:graphql", "body:graphql:vars", "body:grpc", "body:ws", "vars:pre-request", "vars:post-response", "assert",
        "script:", "tests", "app", "settings", "docs",
    ];

    /// <summary>
    /// <paramref name="source"/> with the request's name and <c>seq</c> set, each only when given,
    /// in the last <c>meta</c> block (whose values win, as Bruno merges them), or a new one first.
    /// </summary>
    public static (string? Text, string? Error) SetInfo(string source, string? name, int? seq)
    {
        ArgumentNullException.ThrowIfNull(source);
        var (document, error) = BruParser.Parse(source, BruGrammar.Request);
        if (document is null)
        {
            return (null, $"it no longer reads as a .bru file: {error!.Message}");
        }

        var edits = new Edits(source);
        var meta = document.Blocks.LastOrDefault(b => b.Name == "meta");
        if (meta is null)
        {
            var lines = new List<string>();
            if (name is not null)
            {
                lines.Add($"name: {name}");
            }

            if (seq is { } number)
            {
                lines.Add($"seq: {number.ToString(CultureInfo.InvariantCulture)}");
            }

            edits.Insert(0, $"meta {{\n{BruWriter.Indent(string.Join('\n', lines), 1)}\n}}\n\n");
            return edits.Apply() is { } added ? (added, null) : (null, Overlap);
        }

        var block = new Block(edits, meta);
        if (name is not null)
        {
            block.Set("name", name, after: []);
        }

        if (seq is { } value)
        {
            block.Set("seq", value.ToString(CultureInfo.InvariantCulture), after: ["type", "name"]);
        }

        return edits.Apply() is { } text ? (text, null) : (null, Overlap);
    }

    /// <summary>
    /// <paramref name="source"/> with what a collection tab edits (decision 105) changed from
    /// <paramref name="before"/> to <paramref name="after"/>: only the parts that differ, each in
    /// place. Or why the file's shape doesn't allow it.
    /// </summary>
    public static (string? Text, string? Error) SetContent(string source, CollectionRequestContent before, CollectionRequestContent after)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var (document, parseError) = BruParser.Parse(source, BruGrammar.Request);
        if (document is null)
        {
            return (null, $"it no longer reads as a .bru file: {parseError!.Message}");
        }

        var edits = new Edits(source);
        var blocks = document.Blocks;
        var methodBlocks = blocks.Where(b => MethodBlocks.Contains(b.Name)).ToList();
        var requestChanged = before.Method != after.Method || before.Url != after.Url || before.Body.Kind != after.Body.Kind || before.Auth.Mode != after.Auth.Mode;
        if (requestChanged && methodBlocks.Count == 0)
        {
            return (null, "it has no method block (get { … }, post { … }) to save the request into.");
        }

        if (before.Method != after.Method)
        {
            SetMethod(edits, methodBlocks[^1], after.Method.ToLowerInvariant());
        }

        if (before.Url != after.Url)
        {
            SetInMethodBlocks(edits, methodBlocks, "url", BruWriter.Url(after.Url), after: ["method"]);
        }

        if (before.Body.Kind != after.Body.Kind)
        {
            // The old untyped body block sets the body type to JSON wherever it stands.
            if (after.Body.Kind != CollectionBodyKind.Json && blocks.Any(b => b.Name == "body"))
            {
                return (null, "it has Bruno's old untyped body { … } block, which makes the body JSON whatever its type says. Open and save it in Bruno once, which writes it as body:json, then change its type here.");
            }

            SetInMethodBlocks(edits, methodBlocks, "body", BruWriter.BodyMode(after.Body.Kind), after: ["url", "method"]);
        }

        if (before.Auth.Mode != after.Auth.Mode)
        {
            SetInMethodBlocks(edits, methodBlocks, "auth", after.Auth.Mode, after: ["body", "url", "method"]);
        }

        // In jsonToBru's order, so blocks added at one place land in the order Bruno writes them.
        static IEnumerable<CollectionParam> Of(IEnumerable<CollectionParam> all, CollectionParamKind kind) => all.Where(p => p.Kind == kind);
        if (!Of(before.Params, CollectionParamKind.Query).SequenceEqual(Of(after.Params, CollectionParamKind.Query)))
        {
            SetRows(edits, blocks, ["query", "params:query"], "params:query", [.. Of(after.Params, CollectionParamKind.Query).Select(p => new Row(p.Name, p.Value, p.Enabled))], path: false);
        }

        if (!Of(before.Params, CollectionParamKind.Path).SequenceEqual(Of(after.Params, CollectionParamKind.Path)))
        {
            SetRows(edits, blocks, ["params:path"], "params:path", [.. Of(after.Params, CollectionParamKind.Path).Select(p => new Row(p.Name, p.Value, p.Enabled))], path: true);
        }

        if (!before.Headers.SequenceEqual(after.Headers))
        {
            SetRows(edits, blocks, ["headers"], "headers", [.. after.Headers.Select(h => new Row(h.Name, h.Value, h.Enabled))], path: false);
        }

        if (before.Auth != after.Auth && SetAuth(edits, blocks, before.Auth, after.Auth) is { } authError)
        {
            return (null, authError);
        }

        if (before.Body != after.Body && SetBody(edits, blocks, after.Body) is { } bodyError)
        {
            return (null, bodyError);
        }

        if (before.Settings != after.Settings)
        {
            SetSettings(edits, blocks, before.Settings, after.Settings);
        }

        return edits.Apply() is { } text ? (text, null) : (null, Overlap);
    }

    private const string Overlap = "two of INU's changes to it would overlap. This is a bug in INU; please report it with the file.";

    /// <summary>
    /// The method: the <c>method:</c> value where the block has one, otherwise the block's own name,
    /// which becomes <c>http</c> with a <c>method:</c> for a method Bruno has no block for.
    /// </summary>
    private static void SetMethod(Edits edits, BruBlock block, string method)
    {
        if (block.Pairs.LastOrDefault(p => p.Key == "method") is { } pair)
        {
            edits.Replace(pair.ValueOffset, pair.End - pair.ValueOffset, method);
            return;
        }

        if (BruWriter.StandardMethods.Contains(method))
        {
            edits.Replace(block.Offset, block.Name.Length, method);
            return;
        }

        edits.Replace(block.Offset, block.Name.Length, "http");
        new Block(edits, block).InsertFirst($"method: {method}");
    }

    /// <summary>
    /// A value of the request's method block: where the last method block that names it has it
    /// (later blocks win, as Bruno merges them), or added to the last method block.
    /// </summary>
    private static void SetInMethodBlocks(Edits edits, List<BruBlock> methodBlocks, string key, string value, string[] after)
    {
        var holder = methodBlocks.LastOrDefault(b => b.Pairs.Any(p => p.Key == key)) ?? methodBlocks[^1];
        new Block(edits, holder).Set(key, value, after);
    }

    /// <summary>
    /// An auth's blocks (decision 135), as Bruno's app saves them. A changed mode keeps no other
    /// mode's block: Bruno's <c>updateRequestAuthMode</c> starts the new mode afresh, so every
    /// <c>auth:</c> block goes and the new mode's is written as <c>jsonToBru</c> writes it, unless
    /// every field is empty (Bruno writes none until one is typed). The same mode's fields are set
    /// in its last block, the one Bruno reads, each only where its first pair (the one Bruno reads)
    /// differs, or added after the field before it; other blocks stay, as Bruno keeps them.
    /// </summary>
    private static string? SetAuth(Edits edits, IReadOnlyList<BruBlock> blocks, CollectionAuth before, CollectionAuth after)
    {
        var fields = CollectionAuthModes.Fields(after);
        var name = "auth:" + after.Mode;
        var modeChanged = before.Mode != after.Mode;
        var existing = modeChanged ? null : blocks.LastOrDefault(b => b.Name == name);
        var changed = fields.Where(f => (existing?.Pairs.FirstOrDefault(p => p.Key == f.Key)?.Text ?? "") != f.Value).ToList();
        foreach (var (key, value) in changed)
        {
            if (BruLimits.AuthFieldProblem(after.Mode, key, value) is { } problem)
            {
                return problem;
            }
        }

        if (modeChanged)
        {
            RemoveBlocks(edits, blocks, blocks.Where(b => b.Name.StartsWith("auth:", StringComparison.Ordinal)));
        }

        if (existing is null)
        {
            if (changed.Count > 0)
            {
                AddBlock(edits, blocks, name, $"{name} {{\n{BruWriter.Indent(string.Join('\n', fields.Select(f => $"{f.Key}: {f.Value}")), 1)}\n}}");
            }

            return null;
        }

        var block = new Block(edits, existing);
        var previous = new List<string>();
        foreach (var (key, value) in fields)
        {
            if (changed.Any(c => c.Key == key))
            {
                if (existing.Pairs.FirstOrDefault(p => p.Key == key) is { } pair)
                {
                    edits.Replace(pair.ValueOffset, pair.End - pair.ValueOffset, value);
                }
                else
                {
                    block.Set(key, value, after: [.. Enumerable.Reverse(previous)]);
                }
            }

            previous.Add(key);
        }

        return null;
    }

    /// <summary>The blocks that hold <paramref name="body"/>, where they differ from what the file has.</summary>
    private static string? SetBody(Edits edits, IReadOnlyList<BruBlock> blocks, CollectionBody body)
    {
        switch (body.Kind)
        {
            case CollectionBodyKind.Json or CollectionBodyKind.Text or CollectionBodyKind.Xml or CollectionBodyKind.Sparql:
                var name = BruWriter.TextBlockName(body.Kind);
                SetText(edits, blocks, body.Kind == CollectionBodyKind.Json ? [name, "body"] : [name], name, body.Data);
                return null;
            case CollectionBodyKind.GraphQL:
                SetText(edits, blocks, ["body:graphql"], "body:graphql", body.GraphQLQuery);
                SetText(edits, blocks, ["body:graphql:vars"], "body:graphql:vars", body.GraphQLVariables);
                return null;
            case CollectionBodyKind.FormUrlEncoded:
                SetRows(edits, blocks, ["body:form-urlencoded"], "body:form-urlencoded", [.. body.Fields.Select(f => new Row(f.Name, f.Value, f.Enabled))], path: false);
                return null;
            case CollectionBodyKind.File:
                var files = blocks.Where(b => b.Name == "body:file").ToList();
                var text = BruWriter.BodyBlocks(body).TrimEnd('\n');
                if (files.Count == 0)
                {
                    if (text.Length > 0)
                    {
                        AddBlock(edits, blocks, "body:file", text);
                    }
                }
                else if (text.Length == 0)
                {
                    RemoveBlocks(edits, blocks, files);
                }
                else
                {
                    edits.Replace(files[^1].Offset, files[^1].End - files[^1].Offset, text);
                    RemoveBlocks(edits, blocks, files.Take(files.Count - 1));
                }

                return null;
            case CollectionBodyKind.None or CollectionBodyKind.MultipartForm:
                // A multipart body isn't edited (decision 117); choosing none leaves every body's block as Bruno does.
                return null;
            default:
                return $"INU can't write a {body.Kind} body into a .bru file.";
        }
    }

    /// <summary>
    /// A text block (a body's text, a GraphQL query): the last of <paramref name="names"/> replaced
    /// with <paramref name="text"/> when it reads differently, or added; every one of them taken
    /// out for empty text, which Bruno doesn't write. Earlier blocks of the same name, which Bruno
    /// reads and then overwrites, are left as they are.
    /// </summary>
    private static void SetText(Edits edits, IReadOnlyList<BruBlock> blocks, string[] names, string blockName, string text)
    {
        var existing = blocks.Where(b => names.Contains(b.Name)).ToList();
        if (text.Length == 0)
        {
            RemoveBlocks(edits, blocks, existing);
            return;
        }

        if (existing.Count == 0)
        {
            AddBlock(edits, blocks, blockName, BruWriter.TextBlock(blockName, text));
            return;
        }

        var last = existing[^1];
        if (last.Text != text)
        {
            edits.Replace(last.Offset, last.End - last.Offset, BruWriter.TextBlock(last.Name, text));
        }
    }

    /// <summary>A header, parameter, or form field as one row of its block.</summary>
    private sealed record Row(string Name, string Value, bool Enabled)
    {
        public static Row Of(BruPair pair) =>
            pair.Key.StartsWith('~') ? new Row(pair.Key[1..], pair.Text, false) : new Row(pair.Key, pair.Text, true);

        public string Write(bool path) => path
            ? (Enabled ? "" : "~") + BruWriter.PathRow(Name, Value)
            : BruWriter.Row(Name, Value, Enabled);
    }

    /// <summary>
    /// The rows of every block in <paramref name="names"/>, in file order, made <paramref name="now"/>:
    /// the longest run that reads the same is kept as written, rows between are changed in place
    /// (annotations above them kept), and the rest removed or added on lines of their own. No rows
    /// takes the blocks out, as Bruno leaves an empty one out; rows where there's no block add one.
    /// </summary>
    private static void SetRows(Edits edits, IReadOnlyList<BruBlock> blocks, string[] names, string blockName, IReadOnlyList<Row> now, bool path)
    {
        var holders = blocks.Where(b => names.Contains(b.Name)).ToList();
        var pairs = holders.SelectMany(b => b.Pairs).ToList();
        if (now.Count == 0)
        {
            RemoveBlocks(edits, blocks, holders);
            return;
        }

        if (pairs.Count == 0)
        {
            var rows = string.Join('\n', now.Select(r => r.Write(path)));
            if (holders.Count == 0)
            {
                AddBlock(edits, blocks, blockName, $"{blockName} {{\n{BruWriter.Indent(rows, 1)}\n}}");
            }
            else
            {
                new Block(edits, holders[^1]).InsertFirst(rows);
            }

            return;
        }

        var steps = RowAlignment.Align(pairs.Select(Row.Of).ToList(), now);
        BruPair? previous = null;
        foreach (var (from, to) in steps)
        {
            switch (from, to)
            {
                case ({ } i, { } j):
                    var pair = pairs[i];
                    if (Row.Of(pair) != now[j])
                    {
                        edits.Replace(pair.Offset, pair.End - pair.Offset, IndentRest(now[j].Write(path), IndentOf(edits.Source, pair)));
                    }

                    previous = pair;
                    break;
                case ({ } i, null):
                    edits.Remove(LinesOf(edits.Source, pairs[i]));
                    break;
                case (null, { } j):
                    if (previous is not null)
                    {
                        var indent = IndentOf(edits.Source, previous);
                        edits.Insert(previous.End, "\n" + indent + IndentRest(now[j].Write(path), indent));
                    }
                    else
                    {
                        var first = pairs[0];
                        var indent = IndentOf(edits.Source, first);
                        var start = LinesOf(edits.Source, first).Start;
                        edits.Insert(start, start == first.Start
                            ? IndentRest(now[j].Write(path), indent) + "\n" + indent
                            : indent + IndentRest(now[j].Write(path), indent) + "\n");
                    }

                    break;
            }
        }
    }

    /// <summary>
    /// The timeout, following redirects, and the redirect ceiling, each set only when it changed,
    /// in the last settings block (each block sets its own timeout, and a later one wins, as Bruno
    /// reads them), or in a new one holding only what changed.
    /// </summary>
    private static void SetSettings(Edits edits, IReadOnlyList<BruBlock> blocks, CollectionRequestSettings before, CollectionRequestSettings after)
    {
        var timeout = (after.TimeoutMs ?? 0).ToString(CultureInfo.InvariantCulture);
        var follow = after.FollowRedirects ? "true" : "false";
        var max = after.MaxRedirects?.ToString(CultureInfo.InvariantCulture);
        var all = blocks.Where(b => b.Name == "settings").ToList();
        if (all.Count == 0)
        {
            var lines = new List<string>();
            if (before.TimeoutMs != after.TimeoutMs)
            {
                lines.Add($"timeout: {timeout}");
            }

            if (before.FollowRedirects != after.FollowRedirects)
            {
                lines.Add($"followRedirects: {follow}");
            }

            if (before.MaxRedirects != after.MaxRedirects && max is not null)
            {
                lines.Add($"maxRedirects: {max}");
            }

            if (lines.Count > 0)
            {
                AddBlock(edits, blocks, "settings", $"settings {{\n{BruWriter.Indent(string.Join('\n', lines), 1)}\n}}");
            }

            return;
        }

        var block = new Block(edits, all[^1]);
        if (before.TimeoutMs != after.TimeoutMs)
        {
            block.Set("timeout", timeout, after: ["encodeUrl"]);
        }

        if (before.FollowRedirects != after.FollowRedirects)
        {
            block.Set("followRedirects", follow, after: ["timeout", "encodeUrl"]);
        }

        if (before.MaxRedirects != after.MaxRedirects)
        {
            if (max is null)
            {
                // No ceiling: no block may name one.
                foreach (var pair in all.SelectMany(b => b.Pairs).Where(p => p.Key == "maxRedirects"))
                {
                    edits.Remove(LinesOf(edits.Source, pair));
                }
            }
            else
            {
                block.Set("maxRedirects", max, after: ["followRedirects", "timeout", "encodeUrl"]);
            }
        }
    }

    /// <summary>A new block, before the first block Bruno writes after it, or after the last.</summary>
    private static void AddBlock(Edits edits, IReadOnlyList<BruBlock> blocks, string name, string text)
    {
        var rank = Rank(name);
        if (blocks.FirstOrDefault(b => Rank(b.Name) > rank) is { } next)
        {
            edits.Insert(next.Offset, text + "\n\n");
        }
        else if (blocks.Count > 0)
        {
            edits.Insert(blocks[^1].End, "\n\n" + text);
        }
        else
        {
            edits.Insert(edits.Source.Length, text + "\n");
        }
    }

    /// <summary>Takes out each block with the blank lines after it (or before it, for the file's last block).</summary>
    private static void RemoveBlocks(Edits edits, IReadOnlyList<BruBlock> blocks, IEnumerable<BruBlock> remove)
    {
        foreach (var block in remove)
        {
            var index = IndexOf(blocks, block);
            if (index + 1 < blocks.Count)
            {
                edits.Remove((block.Offset, blocks[index + 1].Offset));
            }
            else if (index > 0)
            {
                edits.Remove((blocks[index - 1].End, block.End));
            }
            else
            {
                edits.Remove((block.Offset, edits.Source.Length));
            }
        }
    }

    private static int IndexOf(IReadOnlyList<BruBlock> blocks, BruBlock block)
    {
        for (var i = 0; i < blocks.Count; i++)
        {
            if (ReferenceEquals(blocks[i], block))
            {
                return i;
            }
        }

        return -1;
    }

    private static int Rank(string name)
    {
        if (MethodBlocks.Contains(name))
        {
            return 1;
        }

        if (name is "query")
        {
            return Array.IndexOf(BlockOrder, "params:query");
        }

        if (name is "body")
        {
            return Array.IndexOf(BlockOrder, "body:json");
        }

        var index = Array.IndexOf(BlockOrder, name);
        if (index >= 0)
        {
            return index;
        }

        foreach (var prefix in new[] { "auth:", "script:" })
        {
            if (name.StartsWith(prefix, StringComparison.Ordinal))
            {
                return Array.IndexOf(BlockOrder, prefix);
            }
        }

        return BlockOrder.Length;
    }

    /// <summary>
    /// The whole lines a pair (and the annotations above it) is on, with the line break after it,
    /// when nothing else is on them; otherwise only the pair itself.
    /// </summary>
    private static (int Start, int End) LinesOf(string source, BruPair pair)
    {
        var lineStart = source.LastIndexOf('\n', Math.Max(pair.Start - 1, 0)) + 1;
        if (pair.Start == 0)
        {
            lineStart = 0;
        }

        var end = pair.End;
        while (end < source.Length && source[end] is ' ' or '\t')
        {
            end++;
        }

        var aloneBefore = source.AsSpan(lineStart, pair.Start - lineStart).Trim(" \t").IsEmpty;
        if (!aloneBefore || (end < source.Length && source[end] is not ('\r' or '\n')))
        {
            return (pair.Start, pair.End);
        }

        if (end < source.Length && source[end] == '\r')
        {
            end++;
        }

        if (end < source.Length && source[end] == '\n')
        {
            end++;
        }

        return (lineStart, end);
    }

    /// <summary>The spaces before a pair on its line, or a block's usual two when something else is there.</summary>
    private static string IndentOf(string source, BruPair pair)
    {
        var lineStart = pair.Start == 0 ? 0 : source.LastIndexOf('\n', pair.Start - 1) + 1;
        var before = source[lineStart..pair.Start];
        return before.Trim(' ', '\t').Length == 0 ? before : "  ";
    }

    /// <summary>A pair's later lines (a <c>'''</c> value's) one block deeper, as jsonToBru indents the whole row.</summary>
    private static string IndentRest(string text, string indent) => text.Replace("\n", "\n" + indent, StringComparison.Ordinal);

    /// <summary>A dictionary block's pairs, set and added in place.</summary>
    private sealed class Block(Edits edits, BruBlock block)
    {
        /// <summary>
        /// The value of <paramref name="key"/>: replaced where its last pair is, or added after the
        /// first of <paramref name="after"/> the block has (by that key's last pair), or first.
        /// </summary>
        public void Set(string key, string value, string[] after)
        {
            if (block.Pairs.LastOrDefault(p => p.Key == key) is { } pair)
            {
                if (edits.Source[pair.ValueOffset..pair.End] != value || pair.List is not null)
                {
                    edits.Replace(pair.ValueOffset, pair.End - pair.ValueOffset, value);
                }

                return;
            }

            foreach (var previous in after)
            {
                if (block.Pairs.LastOrDefault(p => p.Key == previous) is { } anchor)
                {
                    var indent = IndentOf(edits.Source, anchor);
                    edits.Insert(anchor.End, $"\n{indent}{key}: {IndentRest(value, indent)}");
                    return;
                }
            }

            InsertFirst($"{key}: {value}");
        }

        /// <summary>A pair (or rows) as the block's first, on lines of their own.</summary>
        public void InsertFirst(string text)
        {
            if (block.Pairs.Count > 0)
            {
                var first = block.Pairs[0];
                var indent = IndentOf(edits.Source, first);
                var lines = LinesOf(edits.Source, first);
                edits.Insert(lines.Start, lines.Start == first.Start
                    ? IndentRest(text, indent) + "\n" + indent
                    : indent + IndentRest(text, indent) + "\n");
                return;
            }

            // An empty block is `name {` and its closing `}` on the next line.
            var brace = edits.Source.IndexOf('{', block.Offset + block.Name.Length);
            edits.Insert(brace + 1, "\n" + BruWriter.Indent(text, 1));
        }
    }

    /// <summary>
    /// Replacements, insertions, and removals in one source text, by offset, applied together.
    /// Insertions at one offset land in the order asked for, before anything removed from there;
    /// removals that overlap are merged. What is written takes the file's own line endings.
    /// </summary>
    private sealed class Edits(string source)
    {
        private readonly List<(int Offset, int Length, string Text, int Order)> _edits = [];
        private readonly List<(int Start, int End)> _removals = [];
        private readonly string _lineEnding = source.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

        public string Source => source;

        public void Replace(int offset, int length, string text) => _edits.Add((offset, length, text, _edits.Count));

        public void Insert(int offset, string text) => Replace(offset, 0, text);

        public void Remove((int Start, int End) range) => _removals.Add(range);

        /// <summary>The whole text with every edit made, or <c>null</c> when two would overlap.</summary>
        public string? Apply()
        {
            var all = new List<(int Offset, int Length, string Text, int Order)>(_edits);
            foreach (var (start, end) in Merge(_removals))
            {
                all.Add((start, end - start, "", int.MaxValue));
            }

            var ordered = all.OrderBy(e => e.Offset).ThenBy(e => e.Length == 0 ? 0 : 1).ThenBy(e => e.Order).ToList();
            var text = new StringBuilder();
            var at = 0;
            foreach (var (offset, length, replacement, _) in ordered)
            {
                if (offset < at)
                {
                    return null;
                }

                text.Append(source, at, offset - at).Append(LineEndings(replacement));
                at = offset + length;
            }

            return text.Append(source, at, source.Length - at).ToString();
        }

        private static List<(int Start, int End)> Merge(List<(int Start, int End)> ranges)
        {
            var merged = new List<(int Start, int End)>();
            foreach (var range in ranges.OrderBy(r => r.Start))
            {
                if (merged.Count > 0 && range.Start <= merged[^1].End)
                {
                    merged[^1] = (merged[^1].Start, Math.Max(merged[^1].End, range.End));
                }
                else
                {
                    merged.Add(range);
                }
            }

            return merged;
        }

        private string LineEndings(string text) =>
            _lineEnding == "\n" ? text : text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal);
    }
}
