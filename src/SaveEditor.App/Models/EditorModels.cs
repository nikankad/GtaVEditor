using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using SaveEditor.GtaV;

namespace SaveEditor.App;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Raise(params string[] names)
    {
        foreach (var n in names) PropertyChanged?.Invoke(this, new(n));
    }

    /// <summary>Re-reads every property (after another view changed the same save bytes).</summary>
    public void Refresh() => PropertyChanged?.Invoke(this, new(""));
}

/// <summary>A 0–100 skill; the slider writes straight into the save.</summary>
public sealed class SkillModel(GtaVSaveDocument doc, StatDefinition def, Action onChanged) : Observable
{
    public string Label => def.Label;

    public double Value
    {
        get => doc.GetStat(def);
        set
        {
            long v = Math.Clamp((long)Math.Round(value), def.Min, def.Max);
            if (v == doc.GetStat(def)) return;
            doc.SetStat(def, v);
            onChanged();
            Raise(nameof(Value));
        }
    }

    public void Max() => Value = def.Max;
}

/// <summary>One character's money and skills.</summary>
public sealed class CharacterModel : Observable, IDataErrorInfo
{
    private readonly GtaVSaveDocument _doc;
    private readonly StatDefinition? _cash;
    private readonly Action _onChanged;
    private string? _cashError, _pendingCash;

    public CharacterModel(GtaVSaveDocument doc, string name, Action onChanged)
    {
        _doc = doc;
        _onChanged = onChanged;
        Name = name;
        var mine = StatCatalog.All.Where(d => d.Character == name && d.Editable && doc.Stats.Has(d.Kind, d.Name)).ToList();
        _cash = mine.FirstOrDefault(d => d.Name.EndsWith("_TOTAL_CASH"));
        Skills = mine.Where(d => d.Unit == "%").Select(d => new SkillModel(doc, d, onChanged)).ToList();
    }

    public string Name { get; }
    public ImageSource? Portrait => GamePictures.Character(Name);
    public ImageSource? Banner => GamePictures.Banner(Name);
    public Brush Colour => GamePictures.CharacterColour(Name);
    public IReadOnlyList<SkillModel> Skills { get; }
    public bool HasCash => _cash != null;

    public string Cash
    {
        get => _pendingCash ?? (_cash == null ? "" : $"${_doc.GetStat(_cash):N0}");
        set
        {
            _cashError = null;
            _pendingCash = null;
            if (_cash == null) return;
            var text = value.Replace(",", "").Replace("$", "").Trim();
            if (!long.TryParse(text, out var n)) (_cashError, _pendingCash) = ("Enter an amount in dollars, e.g. 1,000,000.", value);
            else if (n < _cash.Min || n > _cash.Max) (_cashError, _pendingCash) = ($"Cash must be between $0 and ${_cash.Max:N0}.", value);
            else if (n != _doc.GetStat(_cash))
            {
                _doc.SetStat(_cash, n);
                _onChanged();
            }
            Raise(nameof(Cash), nameof(CashError));
        }
    }

    public string CashError => _cashError ?? "";

    public void MaxSkills()
    {
        foreach (var s in Skills) s.Max();
    }

    public string Error => _cashError ?? "";
    public string this[string column] => column == nameof(Cash) ? _cashError ?? "" : "";
}

/// <summary>One weapon card: ticking gives the weapon, unticking takes it away.</summary>
public sealed class WeaponModel(CharacterWeapon weapon, Action onChanged) : Observable, IDataErrorInfo
{
    private string? _error, _pending;

    public CharacterWeapon Weapon => weapon;
    public string Label => weapon.Weapon.Label;
    public ImageSource? Picture => GamePictures.Weapon(weapon.Weapon.Id);
    public bool UsesAmmo => weapon.Weapon.UsesAmmo;
    public Visibility AmmoVisibility => UsesAmmo ? Visibility.Visible : Visibility.Collapsed;
    public string MaxText => $"of {weapon.Weapon.MaxAmmo:N0}";

    public bool Owned
    {
        get => weapon.Owned;
        set
        {
            if (value == weapon.Owned) return;
            if (value) weapon.Give(); else weapon.Remove();
            _error = _pending = null;
            onChanged();
            RefreshAll();
        }
    }

    public string Ammo
    {
        get => _pending ?? (weapon.Owned ? weapon.Ammo.ToString("N0") : "");
        set
        {
            _error = _pending = null;
            if (!weapon.Owned) { Refresh(); return; }
            if (!int.TryParse(value.Replace(",", "").Trim(), out var n)) (_error, _pending) = ("Enter a whole number.", value);
            else if (n < 0 || n > weapon.Weapon.MaxAmmo) (_error, _pending) = ($"Between 0 and {weapon.Weapon.MaxAmmo:N0}.", value);
            else if (n != weapon.Ammo)
            {
                weapon.Ammo = n;
                onChanged();
            }
            Refresh();
        }
    }

    public string AmmoError => _error ?? "";

    public void Give() => Owned = true;
    public void Remove() => Owned = false;

    private IReadOnlyList<AttachmentModel>? _attachments;

    /// <summary>Tick boxes for the attachments this weapon can take.</summary>
    public IReadOnlyList<AttachmentModel> Attachments =>
        _attachments ??= weapon.Attachments.Select(a => new AttachmentModel(this, a)).ToList();

    public Visibility AttachmentsVisibility => weapon.Owned && weapon.Attachments.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Brass knuckles only have styles; everything else has attachments.</summary>
    public string AttachmentsTitle => weapon.Attachments.All(a => a.Group == "style") ? "Style" : "Attachments";

    public IReadOnlyList<string> Tints => WeaponTints.Names;
    public Visibility TintVisibility => weapon.Owned && weapon.CanTint ? Visibility.Visible : Visibility.Collapsed;

    public int Tint
    {
        get => weapon.Tint;
        set
        {
            if (!weapon.Owned || !weapon.CanTint || value < 0 || value == weapon.Tint) return;
            weapon.Tint = value;
            onChanged();
        }
    }

    internal bool HasAttachment(WeaponAttachment a) => weapon.HasAttachment(a);

    internal void SetAttachment(WeaponAttachment a, bool on)
    {
        if (!weapon.Owned || on == weapon.HasAttachment(a)) return;
        weapon.SetAttachment(a, on);
        onChanged();
        RefreshAll();
    }

    public void FitAllAttachments()
    {
        if (!weapon.Owned || weapon.Attachments.Count == 0) return;
        weapon.FitAllAttachments();
        onChanged();
        RefreshAll();
    }

    /// <summary>Re-reads the weapon and its attachment tick boxes.</summary>
    public void RefreshAll()
    {
        Refresh();
        foreach (var a in Attachments) a.Refresh();
    }

    public void FillAmmo()
    {
        if (!weapon.Owned || !UsesAmmo || weapon.Ammo == weapon.Weapon.MaxAmmo) return;
        weapon.Ammo = weapon.Weapon.MaxAmmo;
        _error = _pending = null;
        onChanged();
        Refresh();
    }

    public string Error => _error ?? "";
    public string this[string column] => column == nameof(Ammo) ? _error ?? "" : "";
}

public sealed record WeaponGroup(string Category, IReadOnlyList<WeaponModel> Weapons);

/// <summary>One attachment tick box on a weapon card; ticking a clip or scope swaps out the other ones.</summary>
public sealed class AttachmentModel(WeaponModel weapon, WeaponAttachment attachment) : Observable
{
    public string Name => attachment.Name;

    /// <summary>The attachment as the game pictures it (a finish shows the weapon's engraving); null when there is no picture.</summary>
    public ImageSource? Picture => attachment.Group == "finish"
        ? GamePictures.WeaponFinish(weapon.Weapon.Weapon.Id)
        : GamePictures.WeaponPart(weapon.Weapon.Weapon.Id, attachment.Bit);

    public Visibility PictureVisibility => Picture != null ? Visibility.Visible : Visibility.Hidden;

    public bool IsOn
    {
        get => weapon.HasAttachment(attachment);
        set => weapon.SetAttachment(attachment, value);
    }
}

/// <summary>One checklist entry; ticking marks it done in the save and updates the completion figures.</summary>
public sealed class ChecklistItemModel(Checklist checklist, ChecklistItem item, Action onChanged) : Observable
{
    public ChecklistItem Item => item;
    public string Name => item.Name;
    public string Label => item.Label;
    public ImageSource? Picture => GamePictures.Checklist(item.Label);

    /// <summary>Shown under the name for entries that don't count toward 100%.</summary>
    public string Note => item.Required ? "" : item.Weight > 0 ? "Optional" : "Doesn't count toward 100%";

    public Visibility NoteVisibility => Note.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public bool Done
    {
        get => item.Completed;
        set
        {
            if (value == item.Completed) return;
            checklist.SetCompleted(item, value);
            onChanged();
            Raise(nameof(Done));
        }
    }
}

/// <summary>One story mission; ticking marks its mission record completed so the game skips it when the story gets there.</summary>
public sealed class MissionModel(StoryMissions missions, StoryMission mission, Action onChanged) : Observable
{
    public StoryMission Mission => mission;
    public string Name => mission.Name;
    public string Code => mission.Code;
    public ImageSource? Picture => GamePictures.Mission(mission.Code);

    /// <summary>"Smart approach", "Background event", or nothing.</summary>
    public string Note => mission.Choice is { } c
        ? StoryMissions.Choices[c].Options.Single(o => o.Letter == mission.Letter).Name +
          (c == StoryChoice.Ending ? " ending" : " approach")
        : mission.Optional ? "Background event" : "";

    public Visibility NoteVisibility => Note.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>True for the first mission the story still waits on.</summary>
    public bool IsNext => missions.Next == mission;

    public bool Done
    {
        get => mission.Completed;
        set
        {
            if (value == mission.Completed) return;
            missions.SetCompleted(mission, value);
            onChanged();
        }
    }
}

/// <summary>A named place a character can be moved to.</summary>
public sealed record LocationPreset(string Name, float X, float Y, float Z)
{
    // Commonly used ground-level spots near each place.
    public static IReadOnlyList<LocationPreset> All { get; } =
    [
        new("Michael's house (Rockford Hills)", -813.6f, 179.5f, 72.2f),
        new("Franklin's house (Strawberry)", -14.4f, -1438.9f, 31.1f),
        new("Franklin's house (Vinewood Hills)", 7.9f, 548.5f, 176.0f),
        new("Trevor's trailer (Sandy Shores)", 1974.7f, 3819.5f, 33.4f),
        new("Floyd's apartment (Vespucci Beach)", -1150.7f, -1520.7f, 10.6f),
        new("Los Santos International Airport", -1037.0f, -2737.0f, 20.2f),
        new("Mount Chiliad summit", 501.8f, 5604.4f, 797.9f),
        new("Paleto Bay", -130.0f, 6300.0f, 31.3f),
        new("Sandy Shores airfield", 1747.0f, 3273.0f, 41.1f),
        new("Vinewood sign", 711.0f, 1198.0f, 348.5f),
    ];

    public override string ToString() => Name;
}

/// <summary>A place on the location picker's map that a character can be moved to.</summary>
public sealed class LocationSpot(string name, float x, float y, float z, LocationSpot.Kinds kind, string? character = null) : Observable
{
    public enum Kinds { Pickup, Place, Character }

    public string Name => name;
    public float X => x;
    public float Y => y;
    public float Z => z;
    public Kinds Kind => kind;
    public string Area => "Near " + MapLabel.Nearest(x, y).Text;
    public string Coordinates => $"X {x:0}   Y {y:0}   Z {z:0}";
    public ImageSource? Portrait => character == null ? null : GamePictures.Character(character);
    public Brush Colour => character == null ? Brushes.Transparent : GamePictures.CharacterColour(character);

    /// <summary>Marker size on the map: characters as portraits, named places bigger than plain spots.</summary>
    public double Size => kind switch { Kinds.Character => 22, Kinds.Place => 11, _ => 7 };
    public Point MapCentre => MapView.ToMap(x, y);
    public double MapLeft => MapCentre.X - Size / 2;
    public double MapTop => MapCentre.Y - Size / 2;
    public int MapLayer => _selected ? 30 : kind switch { Kinds.Character => 20, Kinds.Place => 10, _ => 0 };

    private bool _selected;

    public bool IsSelected
    {
        get => _selected;
        set
        {
            if (value == _selected) return;
            _selected = value;
            Raise(nameof(IsSelected), nameof(MapLayer));
        }
    }

    public override string ToString() => Name;
}

/// <summary>One character's health, armor, special ability, wanted level and position.</summary>
public sealed class StatusModel(CharacterStatus status, bool current, Action onChanged) : Observable
{
    public string Name => status.Name;
    public ImageSource? Portrait => GamePictures.Character(status.Name);
    public Brush Colour => GamePictures.CharacterColour(status.Name);
    public string CurrentNote => current ? "You play as this character when the save loads" : "";
    public Visibility CurrentVisibility => current ? Visibility.Visible : Visibility.Collapsed;

    public double Health { get => status.Health; set => Set(() => status.Health = (int)Math.Round(value), nameof(Health)); }
    public double Armor { get => status.Armor; set => Set(() => status.Armor = (int)Math.Round(value), nameof(Armor)); }
    public bool AbilityUnlocked { get => status.SpecialAbilityUnlocked; set => Set(() => status.SpecialAbilityUnlocked = value, nameof(AbilityUnlocked)); }
    public double Ability { get => status.SpecialAbility; set => Set(() => status.SpecialAbility = (int)Math.Round(value), nameof(Ability)); }
    public double Wanted { get => status.WantedLevel; set => Set(() => status.WantedLevel = (int)Math.Round(value), nameof(Wanted)); }
    public string WantedText => status.WantedLevel == 0 ? "None" : new string('★', status.WantedLevel);

    public (float X, float Y, float Z) Position => status.Position;
    public string Area => "Near " + MapLabel.Nearest(status.Position.X, status.Position.Y).Text;
    public string Coordinates => $"X {status.Position.X:0}   Y {status.Position.Y:0}   Z {status.Position.Z:0}";

    // Where the character is on the small map in their card.
    public double MapLeft => MapView.ToMap(status.Position.X, status.Position.Y).X - 20;
    public double MapTop => MapView.ToMap(status.Position.X, status.Position.Y).Y - 20;
    public int MapLayer => 0;

    /// <summary>Moves the character to a spot picked on the map.</summary>
    public void MoveTo(LocationSpot spot)
    {
        Set(() => status.Position = (spot.X, spot.Y, spot.Z), "");
    }

    public void MaxAll()
    {
        Health = 100;
        Armor = 100;
        if (AbilityUnlocked) Ability = 100;
    }

    private void Set(Action write, string property)
    {
        write();
        onChanged();
        if (property.Length > 0) Raise(property, nameof(WantedText)); else Refresh();
    }
}

/// <summary>One character's card on the Player tab: money and skills, and health, armor, wanted level and position.</summary>
public sealed class PlayerCardModel(string name, CharacterModel? character, StatusModel? status)
{
    public string Name => name;
    public ImageSource? Portrait => GamePictures.Character(name);
    public ImageSource? Banner => GamePictures.Banner(name);
    public Brush Colour => GamePictures.CharacterColour(name);
    public CharacterModel? Character => character;
    public StatusModel? Status => status;
    public Visibility CharacterVisibility => character != null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility StatusVisibility => status != null ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>The in-game clock as text and a date.</summary>
public sealed class ClockModel(GameClock clock, Action onChanged) : Observable, IDataErrorInfo
{
    private string? _timeError, _pendingTime;

    public string Time
    {
        get => _pendingTime ?? $"{clock.Hour:00}:{clock.Minute:00}";
        set
        {
            _timeError = _pendingTime = null;
            var parts = value.Trim().Split(':');
            if (parts.Length != 2 || !int.TryParse(parts[0], out var h) || !int.TryParse(parts[1], out var m) || h is < 0 or > 23 || m is < 0 or > 59)
                (_timeError, _pendingTime) = ("Enter a time like 13:30.", value);
            else if (h != clock.Hour || m != clock.Minute)
            {
                clock.SetTime(h, m);
                onChanged();
            }
            Raise(nameof(Time));
        }
    }

    public DateTime? Date
    {
        get => clock.Year is >= 1900 and <= 2100 && clock.Month is >= 0 and <= 11 && clock.Day >= 1
               && clock.Day <= DateTime.DaysInMonth(clock.Year, clock.Month + 1)
            ? new DateTime(clock.Year, clock.Month + 1, clock.Day) : null;
        set
        {
            if (value is not { } d || d == Date) return;
            clock.SetDate(d.Year, d.Month - 1, d.Day);
            onChanged();
            Raise(nameof(Date));
        }
    }

    public string Error => _timeError ?? "";
    public string this[string column] => column == nameof(Time) ? _timeError ?? "" : "";
}

/// <summary>One garage parking space on the Vehicles tab.</summary>
public sealed class GarageSlotModel(GarageSlot slot, Action onChanged) : Observable
{
    public GarageSlot Slot => slot;
    public string Space => $"Space {slot.Number}";
    public string VehicleName => slot.VehicleName;
    public ImageSource? Picture => slot.IsEmpty ? null : GamePictures.Vehicle(slot.ModelHash);
    public Visibility PictureVisibility => Picture != null ? Visibility.Visible : Visibility.Collapsed;
    public string PlateText => slot.IsEmpty ? "" : slot.PlateText;
    public bool CanPlace => slot.CanPlace;
    public bool CanEmpty => !slot.IsEmpty;
    public IReadOnlyList<VehicleModel> Vehicles => VehicleCatalog.RoadVehicles;
    public IReadOnlyList<VehicleColour> Colours => VehicleColour.All;
    public VehicleModel? Vehicle { get; set; } = VehicleCatalog.Find(slot.ModelHash) ?? VehicleCatalog.RoadVehicles[0];
    public VehicleColour Colour { get; set; } = VehicleColour.All[0];
    public string ChooseText => slot.IsEmpty ? "Choose a vehicle…" : "Swap for another vehicle…";

    public void Park()
    {
        if (Vehicle == null) return;
        slot.Place(Vehicle, Colour);
        onChanged();
        Refresh();
    }

    public void Empty()
    {
        slot.Clear();
        onChanged();
        Refresh();
    }
}

public sealed record GarageGroup(string Name, string Owner, IReadOnlyList<GarageSlotModel> Slots)
{
    public ImageSource? OwnerPortrait => GamePictures.Character(Owner);
    public Brush OwnerColour => GamePictures.CharacterColour(Owner);
}

/// <summary>A hangar, helipad or boat dock slot on the Vehicles tab.</summary>
public sealed class PropertyVehicleModel(PropertyVehicleSlot slot, Action onChanged) : Observable
{
    public string Owner => slot.Owner;
    public string Place => slot.Location;
    public string VehicleName => slot.VehicleName;
    public bool CanEmpty => !slot.IsEmpty;
    public IReadOnlyList<VehicleModel> Vehicles { get; } = VehicleCatalog.OfClass(slot.VehicleClass);
    public IReadOnlyList<VehicleColour> Colours => VehicleColour.All;
    public VehicleModel? Vehicle { get; set; }
    public VehicleColour Colour { get; set; } = VehicleColour.All[2];
    public ImageSource? Picture => slot.IsEmpty ? null : GamePictures.Vehicle(slot.ModelHash);
    public string ChooseText => slot.IsEmpty ? "Choose a vehicle…" : "Swap for another…";

    public PropertyVehicleModel Init()
    {
        Vehicle = VehicleCatalog.Find(slot.ModelHash) is { } v && Vehicles.Contains(v) ? v : Vehicles[0];
        return this;
    }

    public void Park()
    {
        if (Vehicle == null) return;
        slot.Place(Vehicle, Colour);
        onChanged();
        Refresh();
    }

    public void Empty()
    {
        slot.Clear();
        onChanged();
        Refresh();
    }
}

public sealed record PropertyVehicleGroup(string Title, IReadOnlyList<PropertyVehicleModel> Slots);

/// <summary>A business on the Properties section, with an owner picker.</summary>
public sealed class PropertyModel(Property property, Action onChanged) : Observable
{
    public static readonly string[] Owners = ["Nobody", .. StatCatalog.Characters];

    public string Name => property.Name;
    public string Kind => property.Kind;
    public IReadOnlyList<string> OwnerChoices => Owners;

    public string Owner
    {
        get => property.OwnerIndex is { } i ? StatCatalog.Characters[i] : Owners[0];
        set
        {
            int? index = Array.IndexOf(StatCatalog.Characters, value) is var i and >= 0 ? i : null;
            if (index == property.OwnerIndex) return;
            property.OwnerIndex = index;
            onChanged();
            Raise(nameof(Owner));
        }
    }
}

/// <summary>A category in the Stats page's list.</summary>
public sealed record StatCategory(string Name, int Count);

/// <summary>One row on the Stats page.</summary>
public sealed class StatRowModel(StatEntry entry, Action onChanged) : Observable, IDataErrorInfo
{
    private string? _error, _pending;

    public StatEntry Entry => entry;
    public string Label => entry.Label;
    public string Character => entry.Character == StatBrowser.Everyone ? "" : entry.Character;

    public string Detail => string.Join(" · ", new[]
    {
        (entry.Min, entry.Max) switch
        {
            ({ } min, { } max) => $"{min:N0} to {max:N0}",
            ({ } min, null) => $"{min:N0} or more",
            (null, { } max) => $"{max:N0} or less",
            _ => null,
        },
        entry.ReadOnlyNote,
    }.Where(s => s != null));

    public bool IsReadOnly => entry.IsReadOnly;
    public string? ReadOnlyNote => entry.ReadOnlyNote;
    public Visibility TextVisibility => entry.Type == StatValueType.Bool ? Visibility.Collapsed : Visibility.Visible;
    public Visibility BoolVisibility => entry.Type == StatValueType.Bool ? Visibility.Visible : Visibility.Collapsed;

    public string Text
    {
        get => _pending ?? entry.Text;
        set
        {
            _error = _pending = null;
            if (value.Trim() != entry.Text)
            {
                try
                {
                    entry.SetText(value);
                    onChanged();
                }
                catch (ArgumentException ex)
                {
                    (_error, _pending) = (ex.Message, value);
                }
            }
            Raise(nameof(Text), nameof(Error));
        }
    }

    public bool BoolValue
    {
        get => entry.Type == StatValueType.Bool && entry.BoolValue;
        set
        {
            if (entry.IsReadOnly || value == entry.BoolValue) return;
            entry.BoolValue = value;
            onChanged();
            Raise(nameof(BoolValue));
        }
    }

    public bool Matches(string search) =>
        entry.Label.Contains(search, StringComparison.OrdinalIgnoreCase) || entry.Name.Contains(search, StringComparison.OrdinalIgnoreCase);

    public string Error => _error ?? "";
    public string this[string column] => column == nameof(Text) ? _error ?? "" : "";
}

/// <summary>One Strangers and Freaks mission.</summary>
public sealed class StrangerModel(StrangersAndFreaks all, StrangerMission mission, Action onChanged) : Observable
{
    public StrangerMission Mission => mission;
    public string Name => mission.Name;
    public string Script => mission.Script;
    public ImageSource? Picture => GamePictures.Stranger(mission.Index);

    public bool Done
    {
        get => mission.Completed;
        set
        {
            if (value == mission.Completed) return;
            all.SetCompleted(mission, value);
            onChanged();
        }
    }
}

public sealed record StrangerGroup(string Character, IReadOnlyList<StrangerModel> Missions)
{
    public ImageSource? Picture => GamePictures.Person(Character);
}

/// <summary>A section of the checklist summary: "Missions 32 / 69", worth up to 55%.</summary>
public sealed record ChecklistSummaryRow(string Title, string Count, double Fraction, string Percent);
