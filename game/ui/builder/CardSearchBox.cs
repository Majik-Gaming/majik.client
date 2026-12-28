using Godot;
using Majik.Client.Game.Theme;
using static Majik.Client.Game.Theme.UiKit;

namespace Majik.Client.Game.Ui.Builder;

public partial class CardSearchBox : LineEdit
{
    public CardSearchBox()
    {
        ClearButtonEnabled = true;
        MaxLength = 500;
        this.MinSize(0, Tokens.BuilderSearchHeight).Expand();
        SetMeta("label", "Search cards");
    }
}
