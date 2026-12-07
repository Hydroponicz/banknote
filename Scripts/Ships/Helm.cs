using Banknote.Core;
using Banknote.Players;

namespace Banknote.Ships;

/// <summary>The ship's wheel. Using it puts the player in control of the ship.</summary>
public partial class Helm : Interactable
{
    public Ship Ship { get; set; }
    public PlayerController Operator { get; set; }

    public override bool CanInteract(PlayerController player) => Operator == null || Operator == player;

    public override string GetPrompt(PlayerController player) => Operator == player ? "Leave the helm" : "Take the helm";

    public override void Interact(PlayerController player)
    {
        if (Operator == player) player.LeaveHelm();
        else if (Operator == null) player.EnterHelm(this);
    }
}
