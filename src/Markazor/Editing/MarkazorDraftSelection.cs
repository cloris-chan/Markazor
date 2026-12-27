using Markazor.Core.Setup;

namespace Markazor.Editing;

public sealed record MarkazorDraftSelection(MarkazorRepositoryStatus Repository, string Path, string Sha);
