using Banknote.Core;
using Banknote.Players;

namespace Banknote.Ships;

/// <summary>Lets a swimming player climb back aboard from the stern ladder.</summary>
public partial class BoardingLadder : Interactable
{
    public override bool CanInteract(PlayerController player) => player.IsSwimming;
    public override string GetPrompt(PlayerController player) => "Climb aboard";

    public override void Interact(PlayerController player)
    {
        if (GetParent() is Ship ship) player.TeleportTo(ship.ToGlobal(ship.Parts.BoardingPoint));
    }
}
