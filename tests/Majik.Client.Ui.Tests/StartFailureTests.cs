namespace Majik.Client.Ui.Tests;

public sealed class StartFailureTests
{
    private const string Pack = "Majik.DefinitionPack, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null";

    public static TheoryData<Exception, string> Failures() => new()
    {
        { new FileNotFoundException("x", Pack), "Majik.DefinitionPack.dll is missing. Reinstall Majik to restore it." },
        { new FileNotFoundException("x", "Majik.Bot, Version=1.0.0.0"), "Majik.Bot.dll is missing. Reinstall Majik to restore it." },
        { new BadImageFormatException("Bad IL format.", @"C:\Games\Majik, new\data\Majik.DefinitionPack.dll"), "Majik.DefinitionPack.dll is damaged. Reinstall Majik to restore it." },
        { new BadImageFormatException("Bad IL format."), "One of Majik's files is damaged. Reinstall Majik to restore it." },
        { new FileLoadException("x", Pack), "Majik.DefinitionPack.dll could not be opened. Restart the computer and try again. If that does not help, reinstall Majik." },
        // The runtime names the file on the outer exception only.
        { new FileLoadException("x", Pack, new BadImageFormatException("Bad IL format.")), "Majik.DefinitionPack.dll is damaged. Reinstall Majik to restore it." },
        { new IOException(@"The process cannot access the file 'C:\Games\Majik.DefinitionPack.dll'"), "One of Majik's files could not be opened. Restart the computer and try again. If that does not help, reinstall Majik." },
        { new TypeLoadException("Could not load type"), "Majik's files are damaged or from different versions. Reinstall Majik to restore them." },
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public void APlayerReadsWhichFileAndWhatToDo(Exception cause, string text)
    {
        StartFailure.Message(cause).Should().Be(text);
        StartFailure.Message(new TypeInitializationException("BuildIdentity", new TypeInitializationException("GameSnapshot", cause))).Should().Be(text);
    }
}
