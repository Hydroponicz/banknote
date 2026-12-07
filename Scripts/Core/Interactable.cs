using Godot;
using Banknote.Players;

namespace Banknote.Core;

/// <summary>
/// Base class for anything the player can look at and use (helm, stove, freezer, ladder...).
/// The player's interaction ray hits the Interact physics layer, so give it a CollisionShape3D child.
/// </summary>
public partial class Interactable : Area3D
{
    [Export] public string PromptText = "Use";

    public override void _Ready()
    {
        CollisionLayer = Layers.Interact;
        CollisionMask = 0;
        Monitoring = false;
    }

    public virtual bool CanInteract(PlayerController player) => true;
    public virtual string GetPrompt(PlayerController player) => PromptText;
    public virtual void Interact(PlayerController player) { }

    /// <summary>Convenience: create an interactable with a box shape at a local transform.</summary>
    public static T Create<T>(Node3D parent, string name, Vector3 position, Vector3 size) where T : Interactable, new()
    {
        var area = new T { Name = name, Position = position };
        area.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = size } });
        parent.AddChild(area);
        return area;
    }
}
