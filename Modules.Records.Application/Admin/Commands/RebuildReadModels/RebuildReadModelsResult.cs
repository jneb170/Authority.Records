namespace Modules.Records.Application.Admin.Commands.RebuildReadModels;

public sealed record RebuildReadModelsResult(
    int      NamesRebuilt,
    int      ArrestsRebuilt,
    int      CitationsRebuilt,
    int      IncidentsRebuilt,
    int      ArrestLinksRebuilt,
    int      CitationLinksRebuilt,
    int      MugshotsRebuilt,
    int      MugshotLinksRebuilt,
    int      CasesRebuilt,
    int      InvolvementsRebuilt,
    int      NameMatchKeysRebuilt,
    int      PropertyItemsRebuilt,
    int      VehiclesRebuilt,
    int      FieldContactsRebuilt,
    TimeSpan Elapsed);
