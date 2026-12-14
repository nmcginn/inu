using Inu.Core.Collections.Bru;
using Inu.Core.Collections.OpenCollection;

namespace Inu.Core.Collections;

/// <summary>
/// Writing a collection's request files, in whichever format the collection is (decision 121):
/// OpenCollection YAML (decisions 91, 95, 117) or <c>.bru</c> (M23). <see cref="CollectionEditor"/>
/// and <see cref="CollectionSaver"/> do the rest (where a file goes, never replacing one, the
/// conflict check, reading back) the same way for both.
/// </summary>
internal abstract class RequestFiles
{
    public static RequestFiles Yaml { get; } = new YamlFiles();

    public static RequestFiles Bru { get; } = new BruFiles();

    /// <summary>The format of a collection's files.</summary>
    public static RequestFiles For(CollectionTree collection) =>
        string.Equals(collection.RequestExtension, BruFormat.RequestExtension, StringComparison.Ordinal) ? Bru : Yaml;

    /// <summary>The format of a request's file, by its extension: a YAML collection reads only <c>.yml</c>, a <c>.bru</c> one only <c>.bru</c>.</summary>
    public static RequestFiles For(CollectionRequest request) =>
        request.Path.EndsWith(BruFormat.RequestExtension, StringComparison.OrdinalIgnoreCase) ? Bru : Yaml;

    /// <summary><c>.yml</c> or <c>.bru</c>.</summary>
    public abstract string Extension { get; }

    /// <summary>The files a request can't be called, since Bruno reads them as a folder's or the collection's own.</summary>
    public abstract IReadOnlyList<string> ReservedFileNames { get; }

    /// <summary>A whole new request file, as Bruno writes one.</summary>
    public abstract string NewRequest(NewHttpRequest request);

    /// <summary>The file's text with its name and <c>seq</c> set, each only when given, or why not.</summary>
    public abstract (string? Text, string? Error) SetInfo(CollectionRequest request, string? name, int? seq);

    /// <summary>The file's text with what a collection tab edits changed from what it held to <paramref name="content"/>, or why not.</summary>
    public abstract (string? Text, string? Error) SetContent(CollectionRequest request, CollectionRequestContent content);

    public abstract (CollectionRequest? Request, CollectionFileError? Error) ReadRequest(string path, string text);

    /// <summary>Why a request can't be called <paramref name="name"/> in this format, beyond what any name needs, or <c>null</c>.</summary>
    public abstract string? NameProblem(string name);

    /// <summary>Why this format can't hold <paramref name="content"/> as it is, or <c>null</c>.</summary>
    public abstract string? ContentProblem(CollectionRequestContent content);

    /// <summary>Whether a history entry's body can be kept in the request file exactly, or must go in a file of its own.</summary>
    public abstract bool Holds(CollectionBody body);

    /// <summary>
    /// <paramref name="content"/> as a file in this format would read back: where a format can only
    /// hold one order, and an auth's empty fields as the format reads them (decision 135).
    /// </summary>
    public abstract CollectionRequestContent InFileOrder(CollectionRequestContent content);

    private sealed class YamlFiles : RequestFiles
    {
        public override string Extension => OpenCollectionFormat.RequestExtension;

        public override IReadOnlyList<string> ReservedFileNames { get; } = [OpenCollectionFormat.FolderFileName, OpenCollectionFormat.CollectionFileName];

        public override string NewRequest(NewHttpRequest request) => OpenCollectionWriter.HttpRequest(request);

        public override (string? Text, string? Error) SetInfo(CollectionRequest request, string? name, int? seq) =>
            request.File.Document is { } document ? OpenCollectionEdits.SetInfo(document, name, seq) : (null, "it couldn't be read as YAML.");

        public override (string? Text, string? Error) SetContent(CollectionRequest request, CollectionRequestContent content) =>
            request.File.Document is { } document
                ? OpenCollectionEdits.SetContent(document, request.Kind, CollectionRequestContent.Of(request), content)
                : (null, "it couldn't be read as YAML.");

        public override (CollectionRequest? Request, CollectionFileError? Error) ReadRequest(string path, string text) => OpenCollectionReader.ReadRequest(path, text);

        public override string? NameProblem(string name) => null;

        public override string? ContentProblem(CollectionRequestContent content) => null;

        public override bool Holds(CollectionBody body) => true;

        public override CollectionRequestContent InFileOrder(CollectionRequestContent content)
        {
            ArgumentNullException.ThrowIfNull(content);
            var auth = CollectionAuthModes.AsYamlReads(content.Auth);

            // A GraphQL body with neither a query nor variables is no body at all in a YAML file,
            // as Bruno writes it (M12b); a .bru file keeps `body: graphql`.
            var body = content.Body is { Kind: CollectionBodyKind.GraphQL, GraphQLQuery.Length: 0, GraphQLVariables.Length: 0 } ? CollectionBody.None : content.Body;
            return auth == content.Auth && body == content.Body ? content : content with { Auth = auth, Body = body };
        }
    }

    private sealed class BruFiles : RequestFiles
    {
        public override string Extension => BruFormat.RequestExtension;

        public override IReadOnlyList<string> ReservedFileNames { get; } = [BruFormat.FolderFileName, BruFormat.CollectionFileName];

        public override string NewRequest(NewHttpRequest request) => BruWriter.HttpRequest(request);

        public override (string? Text, string? Error) SetInfo(CollectionRequest request, string? name, int? seq) =>
            BruEdits.SetInfo(request.File.Source, name, seq);

        public override (string? Text, string? Error) SetContent(CollectionRequest request, CollectionRequestContent content) =>
            BruEdits.SetContent(request.File.Source, CollectionRequestContent.Of(request), content);

        public override (CollectionRequest? Request, CollectionFileError? Error) ReadRequest(string path, string text) => BruReader.ReadRequest(path, text);

        public override string? NameProblem(string name) => BruLimits.NameProblem(name);

        public override string? ContentProblem(CollectionRequestContent content) => BruLimits.ContentProblem(content);

        public override bool Holds(CollectionBody body) => BruLimits.Holds(body);

        public override CollectionRequestContent InFileOrder(CollectionRequestContent content) => BruLimits.InFileOrder(content);
    }
}
