namespace Majik.Client.Ui;

/// <summary>What the start screen says when a file that ships with the client can't be loaded: the
/// file, when the runtime names it, and what to do. The runtime's own text is for the log, as it
/// can be "Bad IL format." or hold a path.</summary>
public static class StartFailure
{
    public static string Message(Exception failure)
    {
        string? file = null;
        var cause = failure;
        for (var e = failure; e != null; e = e.InnerException)
        {
            cause = e;
            file = FileOf(e) ?? file;
        }
        return cause switch
        {
            FileNotFoundException => $"{file ?? "One of Majik's files"} is missing. Reinstall Majik to restore it.",
            BadImageFormatException => $"{file ?? "One of Majik's files"} is damaged. Reinstall Majik to restore it.",
            IOException or UnauthorizedAccessException =>
                $"{file ?? "One of Majik's files"} could not be opened. Restart the computer and try again. If that does not help, reinstall Majik.",
            _ => "Majik's files are damaged or from different versions. Reinstall Majik to restore them.",
        };
    }

    // An assembly's full name ("Majik.Bot, Version=...") or a path.
    private static string? FileOf(Exception e)
    {
        var name = e switch
        {
            FileNotFoundException f => f.FileName,
            FileLoadException f => f.FileName,
            BadImageFormatException f => f.FileName,
            _ => null,
        };
        if (string.IsNullOrWhiteSpace(name)) return null;
        name = name.Split('\\', '/')[^1].Split(',', 2)[0];
        return name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? name : name + ".dll";
    }
}
