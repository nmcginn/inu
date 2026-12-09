namespace Inu.Core.Http;

/// <summary>The class of a status code, as the CLI and the GUI both present it.</summary>
public enum StatusClass
{
    /// <summary>Anything below 300, including interim 1xx codes.</summary>
    Success,
    Redirect,
    ClientError,
    ServerError,
}

/// <summary>One definition of what a status code means to a person, so the CLI and the GUI can't disagree.</summary>
public static class HttpStatus
{
    public static StatusClass Classify(int statusCode) => statusCode switch
    {
        >= 500 => StatusClass.ServerError,
        >= 400 => StatusClass.ClientError,
        >= 300 => StatusClass.Redirect,
        _ => StatusClass.Success,
    };

    /// <summary>A 4xx or 5xx: what <c>-f</c> treats as a failure.</summary>
    public static bool IsError(int statusCode) => Classify(statusCode) >= StatusClass.ClientError;
}
