namespace Majik.Client.Ui.Decks;

/// <summary>The deck builder's words. Reasons are the engine's and are not written here.</summary>
public static class BuilderCopy
{
    public const string NewDeck = "New deck";
    /// <summary>"New deck" while another format is chosen: it says which kind it makes.</summary>
    public const string NewCommanderDeck = "New Commander deck";
    public const string Edit = "Edit deck";
    public const string Back = "Decks";
    public const string Done = "Done";
    public const string TryAgain = "Try again";

    public const string SearchCards = "Search name, type or text";
    public const string SearchCommanders = "Search for your commander by name, type or text";
    public const string ChooseCommander = "Choose your commander";
    public const string ChooseCommanderHint = "Click a card in the list, or press Enter on it.";
    public const string KeepCommander = "Keep the commander";
    public const string ChangeCommander = "Change";

    public const string AddSecondCommander = "Add a second commander";
    public const string AddCompanion = "Add a companion";
    public const string Companion = "Companion";
    public const string ChooseSecondCommander = "Choose your second commander";
    public const string ChooseCompanion = "Choose your companion";
    public const string SearchSecondCommanders = "Search for your second commander by name, type or text";
    public const string SearchCompanions = "Search for your companion by name, type or text";
    public const string SecondCommanderHint = "Cards that can lead your deck together with";
    public const string CompanionHint = "One card outside the 100. Your deck has to meet its condition.";
    public const string Cancel = "Cancel";
    public const string NoSecondResultsWhy = "Only cards that work in the game and can be a commander beside yours are listed.";
    public const string NoCompanionResultsWhy = "Only companions that work in the game and fit your commander are listed.";
    public const string FinishChoosingFirst = "Choose a card or cancel first, then click the card again.";

    public static string SecondBeside(string commander) => $"{SecondCommanderHint} {commander}.";

    public static string SecondCommanders(int cards) =>
        cards == 1 ? "1 card can be your second commander" : $"{cards} cards can be your second commander";

    public static string Companions(int cards) => cards == 1 ? "1 card can be your companion" : $"{cards} cards can be your companion";

    public const string Loading = "Loading the cards...";
    public const string Confirming = "still checking, a few may drop out";
    public const string NoResults = "No card matches.";
    public const string NoResultsWhy = "Only cards that work in the game and fit your commander are listed.";

    /// <summary>What else than the words and filters keeps cards off the list: only the switches
    /// that are on. Empty when nothing does.</summary>
    public static string NoResultsBecause(bool choosingCommander, bool worksOnly, bool allowedOnly) =>
        choosingCommander
            ? worksOnly ? NoCommanderResultsWhy : "Only cards that can be a commander are listed."
            : (worksOnly, allowedOnly) switch
            {
                (true, true) => NoResultsWhy,
                (true, false) => "Only cards that work in the game are listed.",
                (false, true) => "Only cards that fit your commander are listed.",
                _ => "",
            };

    public const string FilteredResultsWhy = "The filters leave nothing.";
    public const string ClearFilters = "Clear filters";
    public const string WorksOnly = "Works in the game";
    public const string AllowedOnly = "Allowed in this deck";
    public const string NotPlayableYet = "Not playable yet";
    public const string Legendary = "Legendary";
    public const string ManaValue = "Mana value";
    public const string Curve = "Mana value of the nonland cards";

    public static string CannotAdd(string card, string why) => $"{card} can't be added: {why}";

    public static string Kinds(int lands, int creatures, int others) =>
        $"{(lands == 1 ? "1 land" : $"{lands} lands")} · {(creatures == 1 ? "1 creature" : $"{creatures} creatures")} · {others} other";

    public const string NoCommanderResultsWhy = "Only cards that work in the game and can be a commander are listed.";

    public const string CardsHint = "Enter adds · - removes · arrows move";
    public const string CommanderCardsHint = "Enter chooses · arrows move";
    public const string DeckHint = "Type a count · + and - · Del removes";
    public const string PreviewHint = "Rest on a card to see it";

    public const string Undo = "Undo";
    public const string Redo = "Redo";
    public const string Rename = "Rename";
    public const string Duplicate = "Duplicate";
    public const string CopyText = "Copy as text";
    public const string CopiedText = "Copied";
    public const string ChangeACopy = "Change a copy";

    public static string Duplicated(string name) => $"You are now changing \"{name}\".";

    public static string NotDuplicated(string why) => $"The copy was not made: {why}";

    public const string Saved = "Saved";
    public const string Saving = "Saving...";
    public const string NotSaved = "Not saved";
    public const string NotSavedYet = "Choose a commander to save the deck";

    public const string LeaveTitle = "This deck is not saved";
    public const string Stay = "Stay";
    public const string Leave = "Leave without saving";

    public const string OpenInBuilder = "Open in the deck builder";
    public const string OpenTheRest = "Open the rest";

    /// <summary>Said of a list checked in another format, before it is opened.</summary>
    public static string OpensAsCommander(string format) =>
        $"The deck builder makes Commander decks: \"{OpenInBuilder}\" saves this list as a Commander deck, not a {format} one.";
    public const string ImportCards = "Import cards";
    public const string ImportCardsHint = "Paste a list: its cards are added to this deck. Your commander stays.";
    public const string AddToDeck = "Add to the deck";
    public const string AddTheRest = "Add the rest";
    public const string FindReplacementHint = "Search for a card to take its place";

    public static string RemoveThese(int cards, bool commander) =>
        (cards == 1 ? "Remove this card" : $"Remove these {cards} cards") + (commander ? ", your commander too" : "");

    public const string ChooseCommanderFirst = "Choose your commander first, then click the card again.";
    public const string NoCardsRead = "No cards were read from this text.";

    public const string UnknownCard = "unknown card";

    public static string NothingToSearchBy(string card) => $"Nothing is known of {card}, so there is nothing to search by.";

    public static string CommanderRemoved(string card) => $"You removed your commander, {card}. Choose another, or undo.";

    public const string CheckingVerdict = "Checking...";
    public const string NotReady = "Not ready";
    public const string CheckFailed = "The deck could not be checked";

    public static string Ready(int players) => $"Ready to play with {players} players";

    public static string Title(int players) => $"Commander · {players} players";

    public static string Found(int cards) => cards == 1 ? "1 card" : $"{cards} cards";

    public static string Commanders(int cards) => cards == 1 ? "1 card can be your commander" : $"{cards} cards can be your commander";

    public static string InDeck(int copies) => $"in deck: {copies}";

    public static string KeptAs(string name) => $"This deck was changed elsewhere, so your version is kept as \"{name}\".";

    public static string ChecksStopped(string why) => $"The check of the cards stopped: {why}";
}
