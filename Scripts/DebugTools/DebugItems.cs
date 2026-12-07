using System;
using System.Collections.Generic;
using Godot;

namespace Banknote.DebugTools;

/// <summary>One row in the trainer menu.</summary>
public abstract class DebugItem
{
    public string Label;
    public string Description;
    public GodotObject Owner;
    public Func<bool> VisibleWhen;

    public virtual bool IsVisible => VisibleWhen == null || VisibleWhen();
    public virtual bool Selectable => true;
    public virtual string Value => "";
    public virtual Color ValueColor => new(0.85f, 0.85f, 0.85f);
    /// <summary>Cross / Enter.</summary>
    public virtual void Accept(DebugMenu menu) { }
    /// <summary>D-pad left/right. accel grows the longer the button is held.</summary>
    public virtual void Adjust(int dir, float accel) { }
}

public sealed class ActionItem : DebugItem
{
    public Action Callback;
    public override string Value => "";
    public override void Accept(DebugMenu menu) => Callback?.Invoke();
}

public sealed class ToggleItem : DebugItem
{
    public Func<bool> Get;
    public Action<bool> Set;
    public override string Value => Get() ? "ON" : "OFF";
    public override Color ValueColor => Get() ? new Color(0.35f, 1f, 0.45f) : new Color(1f, 0.4f, 0.35f);
    public override void Accept(DebugMenu menu) => Set(!Get());
    public override void Adjust(int dir, float accel) => Set(dir > 0);
}

public sealed class FloatItem : DebugItem
{
    public Func<float> Get;
    public Action<float> Set;
    public float Min, Max, Step, Default;
    public string Format = "0.00";
    public string Suffix = "";
    public override string Value => $"<  {Get().ToString(Format)}{Suffix}  >";
    public override void Accept(DebugMenu menu)
    {
        Set(Default);
        DebugMenu.Notify($"{Label} reset to {Default.ToString(Format)}{Suffix}");
    }
    public override void Adjust(int dir, float accel) => Set(Mathf.Clamp(Get() + dir * Step * accel, Min, Max));
}

public sealed class IntItem : DebugItem
{
    public Func<int> Get;
    public Action<int> Set;
    public int Min, Max, Step = 1, Default;
    public string Suffix = "";
    public override string Value => $"<  {Get()}{Suffix}  >";
    public override void Accept(DebugMenu menu) => Set(Default);
    public override void Adjust(int dir, float accel) =>
        Set(Mathf.Clamp(Get() + dir * Step * Mathf.Max(1, (int)accel), Min, Max));
}

public sealed class ChoiceItem : DebugItem
{
    public string[] Options;
    public Func<int> Get;
    public Action<int> Set;
    public bool ApplyOnAccept;
    int _pending = -1;

    public override string Value
    {
        get
        {
            int i = _pending >= 0 ? _pending : Get();
            string name = i >= 0 && i < Options.Length ? Options[i] : "-";
            return _pending >= 0 && _pending != Get() ? $"<  {name}*  >" : $"<  {name}  >";
        }
    }

    public override void Accept(DebugMenu menu)
    {
        if (ApplyOnAccept && _pending >= 0) { Set(_pending); _pending = -1; }
        else Set((Get() + 1) % Options.Length);
    }

    public override void Adjust(int dir, float accel)
    {
        int cur = _pending >= 0 ? _pending : Get();
        int next = ((cur + dir) % Options.Length + Options.Length) % Options.Length;
        if (ApplyOnAccept) _pending = next; else Set(next);
    }
}

public sealed class InfoItem : DebugItem
{
    public Func<string> Text;
    public override bool Selectable => false;
    public override string Value => Text?.Invoke() ?? "";
    public override Color ValueColor => new(0.6f, 0.85f, 1f);
}

public sealed class PageItem : DebugItem
{
    public DebugPage Target;
    public override bool IsVisible => base.IsVisible && Target.HasVisibleItems;
    public override string Value => ">";
    public override void Accept(DebugMenu menu) => menu.Open(Target);
}

/// <summary>
/// A page of the trainer. Pages are created on demand by path, e.g. DebugMenu.Register(this, "World/Weather", p => ...).
/// Every item added while a Register() callback runs is owned by that node and removed when it leaves the tree.
/// </summary>
public sealed class DebugPage
{
    public string Title { get; }
    public DebugPage Parent { get; }
    public readonly List<DebugItem> Items = new();

    public DebugPage(string title, DebugPage parent)
    {
        Title = title;
        Parent = parent;
    }

    public bool HasVisibleItems
    {
        get
        {
            foreach (var i in Items) if (i.IsVisible) return true;
            return false;
        }
    }

    public string Path => Parent == null ? "MAIN" : $"{Parent.Path}  ›  {Title.ToUpperInvariant()}";

    T Add<T>(T item) where T : DebugItem
    {
        item.Owner = DebugMenu.RegisteringOwner;
        Items.Add(item);
        return item;
    }

    /// <summary>Get or create a sub page.</summary>
    public DebugPage Page(string title, string description = null)
    {
        foreach (var it in Items)
            if (it is PageItem p && p.Label == title) return p.Target;
        var page = new DebugPage(title, this);
        Add(new PageItem { Label = title, Target = page, Description = description ?? $"Open the {title} menu." });
        return page;
    }

    public DebugPage Action(string label, Action callback, string description = null)
    {
        Add(new ActionItem { Label = label, Callback = callback, Description = description });
        return this;
    }

    public DebugPage Toggle(string label, Func<bool> get, Action<bool> set, string description = null)
    {
        Add(new ToggleItem { Label = label, Get = get, Set = set, Description = description });
        return this;
    }

    public DebugPage Float(string label, Func<float> get, Action<float> set, float min, float max, float step,
        string format = "0.00", string suffix = "", string description = null)
    {
        Add(new FloatItem
        {
            Label = label, Get = get, Set = set, Min = min, Max = max, Step = step, Default = get(),
            Format = format, Suffix = suffix,
            Description = (description ?? "") + "  (Accept resets to default)",
        });
        return this;
    }

    public DebugPage Int(string label, Func<int> get, Action<int> set, int min, int max, int step = 1,
        string suffix = "", string description = null)
    {
        Add(new IntItem
        {
            Label = label, Get = get, Set = set, Min = min, Max = max, Step = step, Default = get(),
            Suffix = suffix, Description = (description ?? "") + "  (Accept resets to default)",
        });
        return this;
    }

    public DebugPage Choice(string label, string[] options, Func<int> get, Action<int> set,
        bool applyOnAccept = false, string description = null)
    {
        Add(new ChoiceItem
        {
            Label = label, Options = options, Get = get, Set = set, ApplyOnAccept = applyOnAccept,
            Description = description ?? (applyOnAccept ? "Left/Right to choose, Accept to apply." : null),
        });
        return this;
    }

    public DebugPage Info(string label, Func<string> text, string description = null)
    {
        Add(new InfoItem { Label = label, Text = text, Description = description });
        return this;
    }

    internal void RemoveOwner(GodotObject owner)
    {
        Items.RemoveAll(i => i.Owner == owner);
        foreach (var i in Items)
            if (i is PageItem p) p.Target.RemoveOwner(owner);
    }
}
