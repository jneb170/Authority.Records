using Modules.Records.Application.Interfaces;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.Domain.Entities.Lookups;

namespace Modules.Records.Application.Lookups;

/// <summary>
/// The six kinds of lookup as message types of the interface engine (roadmap 1G.1, D1): versioned, in our words. No <c>InterfaceMessage</c> row is ever written for one (D4):
/// the kind and version are on the lookup's own row, and a connector says which it takes. Criminal history, designed and not built, will be the seventh.
/// </summary>
public static class LookupMessageTypes
{
    public static readonly InterfaceMessageType Person = Of("lookup-person", "Person lookup", "A name with a date of birth, or one number of the person's.");
    public static readonly InterfaceMessageType Vehicle = Of("lookup-vehicle", "Vehicle lookup", "A plate with its state, or a VIN.");
    public static readonly InterfaceMessageType Driver = Of("lookup-driver", "Driver lookup", "A driver license with its state, or a name with a date of birth and sex.");
    public static readonly InterfaceMessageType Gun = Of("lookup-gun", "Gun lookup", "A serial number and a make.");
    public static readonly InterfaceMessageType Article = Of("lookup-article", "Article lookup", "A serial or owner-applied number and a type.");
    public static readonly InterfaceMessageType Boat = Of("lookup-boat", "Boat lookup", "A registration or hull number.");

    /// <summary>In the order of <see cref="LookupKind"/>. A connector that asks takes every one (D30).</summary>
    public static readonly IReadOnlyList<InterfaceMessageType> All = [Person, Vehicle, Driver, Gun, Article, Boat];

    public static InterfaceMessageType For(LookupKind kind) => All[(int)kind];

    private static InterfaceMessageType Of(string key, string name, string description) => new(key, 1, InterfaceDirection.Asks, name, description);
}
