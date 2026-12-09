namespace Inu.Core.Storage;

/// <summary>
/// What counts as an expected failure to read or write a file: a locked, missing, full, or
/// unwritable one. These become values (an error message the user can act on); any other exception
/// from file code is a bug and keeps propagating.
/// </summary>
public static class FileFailure
{
    public static bool IsExpected(Exception e) => e is IOException or UnauthorizedAccessException;
}
