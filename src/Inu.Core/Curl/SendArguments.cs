using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Inu.Core.Http;

namespace Inu.Core.Curl;

/// <summary>How a body argument is read, matching curl's three data options.</summary>
public enum DataKind
{
    /// <summary><c>-d</c>: literal, or <c>@file</c> read with its CR and LF bytes removed.</summary>
    Data,

    /// <summary><c>--data-raw</c>: always literal, even with a leading <c>@</c>.</summary>
    Raw,

    /// <summary><c>--data-binary</c>: literal, or <c>@file</c> read exactly.</summary>
    Binary,
}

public readonly record struct DataArgument(DataKind Kind, string Value, string Option);

/// <summary>Whose arguments these are, which decides what the one non-option argument is and how messages put things.</summary>
public enum ArgumentsFor
{
    /// <summary><c>inu send</c>: the argument is the URL.</summary>
    Send,

    /// <summary><c>inu run</c>: the argument is a collection's request file.</summary>
    Run,

    /// <summary>A curl command pasted into INU's window (decision 138): the argument is the URL.</summary>
    Paste,
}

/// <summary>
/// <c>inu send</c>'s argv, sorted into what each option said, with nothing read or resolved yet.
/// Building the request from this (files, stdin, defaults) is <see cref="RequestBuilder"/>'s job.
/// </summary>
public sealed class SendArguments
{
    public string? Url { get; set; }

    public string? Method { get; set; }

    /// <summary>Every <c>-H</c> value in order, as typed (including <c>@file</c> forms).</summary>
    public List<string> Headers { get; } = [];

    /// <summary>Every data option in order; curl joins them with <c>&amp;</c>.</summary>
    public List<DataArgument> Data { get; } = [];

    public string? User { get; set; }

    /// <summary><c>--bearer</c> (curl's <c>--oauth2-bearer</c>): the token for <c>Authorization: Bearer</c>. A secret, never echoed.</summary>
    public string? Bearer { get; set; }

    /// <summary>How <c>--bearer</c> was spelled, so messages name the option the user typed.</summary>
    public string? BearerSpelling { get; set; }

    /// <summary>
    /// <c>--oauth2-profile</c>: the OAuth 2.0 profile, kept under Settings in INU's window, whose
    /// client-credentials token goes in <c>Authorization: Bearer</c> (decision 132).
    /// </summary>
    public string? OAuth2Profile { get; set; }

    public bool FollowRedirects { get; set; }

    public bool Insecure { get; set; }

    public bool Include { get; set; }

    public bool Verbose { get; set; }

    public string? OutputPath { get; set; }

    /// <summary><c>-m</c> in milliseconds; <c>null</c> for no limit (absent, or curl's <c>-m 0</c>).</summary>
    public int? TimeoutMs { get; set; }

    public bool Compressed { get; set; }

    /// <summary><c>-x</c>: the proxy for every URL; empty turns proxies off, environment included.</summary>
    public string? Proxy { get; set; }

    /// <summary>How <c>-x</c> was spelled, so messages name the option the user typed.</summary>
    public string? ProxySpelling { get; set; }

    /// <summary><c>--noproxy</c>: replaces <c>no_proxy</c>; empty clears it.</summary>
    public string? NoProxy { get; set; }

    /// <summary><c>-U user:password</c>: the proxy's credentials. A secret, never echoed.</summary>
    public string? ProxyUser { get; set; }

    /// <summary><c>-x</c>, <c>--noproxy</c>, and <c>-U</c>, for Core's resolution with curl's precedence (decision 56).</summary>
    public ProxyOverrides ProxyOverrides => new()
    {
        Proxy = Proxy,
        ProxySettingName = ProxySpelling ?? "-x",
        NoProxy = NoProxy,
        UserPassword = ProxyUser,
    };

    public bool Fail { get; set; }

    public bool Raw { get; set; }

    /// <summary><c>--json-result</c>: print the exchange as one JSON object instead of the body (decision 37).</summary>
    public bool JsonResult { get; set; }

    public bool Force { get; set; }

    public bool NoSave { get; set; }

    public bool Help { get; set; }

    /// <summary>Whether <c>-m</c> was given, <c>-m 0</c> (no limit) included.</summary>
    public bool MaxTimeGiven { get; set; }

    /// <summary>The command these are for, as messages name it.</summary>
    public string Command { get; init; } = "inu send";

    /// <summary>Whose arguments these are.</summary>
    public ArgumentsFor For { get; init; }

    /// <summary>
    /// Sorts argv the way curl does: options and the URL in any order, short switches bundled
    /// (<c>-fL</c>), a short option's value attached or separate (<c>-XPOST</c>, <c>-X POST</c>), a
    /// long option's value always separate (curl has no <c>--opt=value</c>). Anything outside the
    /// subset is refused by name with the nearest thing that works.
    /// </summary>
    public static bool TryParse(
        IReadOnlyList<string> args,
        [NotNullWhen(true)] out SendArguments? parsed,
        [NotNullWhen(false)] out string? error) =>
        TryParse(args, ArgumentsFor.Send, out parsed, out error);

    /// <summary>
    /// As <see cref="TryParse(IReadOnlyList{string}, out SendArguments?, out string?)"/>, for
    /// <paramref name="kind"/>: for <c>inu run</c> the one argument that isn't an option is the
    /// request file (in <see cref="Url"/>), and messages say so; for a pasted command, messages
    /// speak of the command rather than of <c>inu send</c>.
    /// </summary>
    public static bool TryParse(
        IReadOnlyList<string> args,
        ArgumentsFor kind,
        [NotNullWhen(true)] out SendArguments? parsed,
        [NotNullWhen(false)] out string? error)
    {
        ArgumentNullException.ThrowIfNull(args);
        var result = new SendArguments
        {
            Command = kind switch { ArgumentsFor.Run => "inu run", ArgumentsFor.Paste => "the curl command", _ => "inu send" },
            For = kind,
        };
        parsed = null;

        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];

            if (arg.StartsWith("--", StringComparison.Ordinal) && arg.Length > 2)
            {
                var spec = SendOptionTable.FindLong(arg);
                if (spec is null)
                {
                    error = DescribeUnknownLong(arg);
                    return false;
                }

                string? value = null;
                if (spec.TakesValue)
                {
                    if (i + 1 >= args.Count)
                    {
                        error = MissingValue(spec, arg);
                        return false;
                    }

                    value = args[++i];
                }

                if (!result.TryApply(spec, arg, value, out error))
                {
                    return false;
                }

                continue;
            }

            if (arg.StartsWith('-') && arg.Length > 1)
            {
                // A bundle of short options: switches, then at most one that takes the rest of the
                // bundle (or the next argument) as its value.
                for (var j = 1; j < arg.Length; j++)
                {
                    var letter = arg[j];
                    var spec = SendOptionTable.FindShort(letter);
                    if (spec is null)
                    {
                        var option = $"-{letter}";
                        var within = arg.Length > 2 ? $" (in '{arg}')" : "";
                        error = $"{option}{within} isn't supported. {SendOptionTable.HintFor(option)}";
                        return false;
                    }

                    string? value = null;
                    if (spec.TakesValue)
                    {
                        if (j + 1 < arg.Length)
                        {
                            value = arg[(j + 1)..];
                        }
                        else if (i + 1 < args.Count)
                        {
                            value = args[++i];
                        }
                        else
                        {
                            error = MissingValue(spec, $"-{letter}");
                            return false;
                        }
                    }

                    if (!result.TryApply(spec, $"-{letter}", value, out error))
                    {
                        return false;
                    }

                    if (spec.TakesValue)
                    {
                        break;
                    }
                }

                continue;
            }

            if (result.Url is not null)
            {
                // `-u admin secret` leaves the password here as a second "URL"; say so without echoing it.
                if (result.User is { } user && !user.Contains(':', StringComparison.Ordinal))
                {
                    error = UserWithoutPassword;
                    return false;
                }

                if (result.ProxyUser is { } proxyUser && !proxyUser.Contains(':', StringComparison.Ordinal))
                {
                    error = ProxyUserWithoutPassword;
                    return false;
                }

                error = kind switch
                {
                    ArgumentsFor.Run => $"inu run sends one request file, but got two: '{result.Url}' and '{arg}'. Quote a path that contains spaces, or run them one at a time.",
                    ArgumentsFor.Paste => $"The curl command has two URLs, '{result.Url}' and '{arg}', and a tab sends one. Quote an argument that contains spaces, or open the URLs one at a time.",
                    _ => $"inu send takes one URL, but got two: '{result.Url}' and '{arg}'. Quote an argument that contains spaces, or send them one at a time.",
                };
                return false;
            }

            result.Url = arg;
        }

        if (result.Help)
        {
            parsed = result;
            error = null;
            return true;
        }

        if (result.Url is null)
        {
            error = kind switch
            {
                ArgumentsFor.Run => "inu run needs a request file from a Bruno collection, for example: inu run api/users/get-user.yml --env local",
                ArgumentsFor.Paste => "The curl command has no URL. Add the one to send to, for example: curl https://api.example.com/health",
                _ => "inu send needs a URL, for example: inu send https://api.example.com/health",
            };
            return false;
        }

        parsed = result;
        error = null;
        return true;
    }

    private bool TryApply(SendOptionSpec spec, string spelled, string? value, [NotNullWhen(false)] out string? error)
    {
        error = null;
        switch (spec.Id)
        {
            case SendOption.Request:
                Method = value;
                break;
            case SendOption.Header:
                Headers.Add(value!);
                break;
            case SendOption.Data:
                Data.Add(new(DataKind.Data, value!, spelled));
                break;
            case SendOption.DataRaw:
                Data.Add(new(DataKind.Raw, value!, spelled));
                break;
            case SendOption.DataBinary:
                Data.Add(new(DataKind.Binary, value!, spelled));
                break;
            case SendOption.User:
                User = value;
                break;
            case SendOption.Bearer:
                Bearer = value;
                BearerSpelling = spelled;
                break;
            case SendOption.OAuth2Profile:
                if (OAuth2Profile is not null && OAuth2Profile != value)
                {
                    error = $"{spelled} was given twice ('{OAuth2Profile}' and '{value}'). A request is sent with one token; keep one.";
                    return false;
                }

                if (value!.Length == 0)
                {
                    error = $"{spelled} needs the name of a profile under Settings → OAuth 2.0 profiles in INU's window, such as {spelled} staging; it was given an empty one.";
                    return false;
                }

                OAuth2Profile = value;
                break;
            case SendOption.Location:
                FollowRedirects = true;
                break;
            case SendOption.Insecure:
                Insecure = true;
                break;
            case SendOption.Include:
                Include = true;
                break;
            case SendOption.Verbose:
                Verbose = true;
                break;
            case SendOption.Output:
                if (OutputPath is not null)
                {
                    error = $"{spelled} was given twice ('{OutputPath}' and '{value}'). {Command} writes one body; keep one.";
                    return false;
                }

                OutputPath = value;
                break;
            case SendOption.MaxTime:
                return TrySetTimeout(spelled, value!, out error);
            case SendOption.Proxy:
                Proxy = value;
                ProxySpelling = spelled;
                break;
            case SendOption.NoProxy:
                NoProxy = value;
                break;
            case SendOption.ProxyUser:
                ProxyUser = value;
                break;
            case SendOption.Compressed:
                Compressed = true;
                break;
            case SendOption.Fail:
                Fail = true;
                break;
            case SendOption.Raw:
                Raw = true;
                break;
            case SendOption.JsonResult:
                JsonResult = true;
                break;
            case SendOption.Force:
                Force = true;
                break;
            case SendOption.NoSave:
                NoSave = true;
                break;
            case SendOption.Help:
                Help = true;
                break;
            default:
                throw new InvalidOperationException($"Unhandled option {spec.Id}.");
        }

        return true;
    }

    private bool TrySetTimeout(string spelled, string value, [NotNullWhen(false)] out string? error)
    {
        // curl reads -m as seconds with an optional fraction, and 0 as "no limit".
        if (!double.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds)
            || !double.IsFinite(seconds)
            || seconds * 1000 > int.MaxValue)
        {
            error = $"{spelled} takes a number of seconds, such as {spelled} 30 or {spelled} 2.5; got '{value}'.";
            return false;
        }

        TimeoutMs = seconds == 0 ? null : (int)Math.Max(1, Math.Ceiling(seconds * 1000));
        MaxTimeGiven = true;
        error = null;
        return true;
    }

    /// <summary>Shared with <see cref="RequestBuilder"/>. Never echoes what was typed, which may be a password.</summary>
    public const string UserWithoutPassword =
        "-u needs the user and password together as one argument, user:password. inu doesn't prompt for a password.";

    /// <summary>Shared with <see cref="RequestBuilder"/>. Never echoes what was typed.</summary>
    public const string ProxyUserWithoutPassword =
        "-U needs the proxy user and password together as one argument, user:password. inu doesn't prompt for a password.";

    private static string MissingValue(SendOptionSpec spec, string spelled) => spec.Id switch
    {
        SendOption.Proxy => $"{spelled} needs a proxy, such as {spelled} http://proxy.example.com:3128, or {spelled} \"\" to use none.",
        SendOption.NoProxy => $"{spelled} needs a list of hosts, such as {spelled} localhost,.internal.example.com, or {spelled} \"\" for none.",
        SendOption.ProxyUser => $"{spelled} needs a user and password, such as {spelled} alice:secret.",
        SendOption.Request => $"{spelled} needs a method, such as {spelled} POST.",
        SendOption.Header => $"{spelled} needs a header, such as {spelled} 'Accept: application/json'.",
        SendOption.User => $"{spelled} needs a user and password, such as {spelled} admin:secret.",
        SendOption.Bearer => $"{spelled} needs a token, such as {spelled} eyJhbGciOi…",
        SendOption.OAuth2Profile => $"{spelled} needs the name of a profile under Settings → OAuth 2.0 profiles in INU's window, such as {spelled} staging.",
        SendOption.Output => $"{spelled} needs a file name, such as {spelled} body.json.",
        SendOption.MaxTime => $"{spelled} needs a number of seconds, such as {spelled} 30.",
        _ => $"{spelled} needs a value: the body, or @file to read it from a file.",
    };

    private static string DescribeUnknownLong(string arg)
    {
        var equals = arg.IndexOf('=', StringComparison.Ordinal);
        if (equals > 2)
        {
            var name = arg[..equals];
            // The value isn't echoed: for --user it is a password.
            if (SendOptionTable.FindLong(name) is { TakesValue: true } spec)
            {
                return $"{name}=<value> isn't understood: like curl, inu takes an option's value as the next argument. Write {name} {spec.ValueName}.";
            }
        }

        return $"{arg} isn't supported. {SendOptionTable.HintFor(arg)}";
    }
}
