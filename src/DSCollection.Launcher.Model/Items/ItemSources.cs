namespace DSCollection.Launcher.Model.Items;

/// <summary>The files <see cref="Ds1ItemCatalog"/> and <see cref="Ds1IconLayout"/> read, in priority order (see <see cref="LauncherSettings.ResolveDs1ItemSources"/>).</summary>
/// <param name="MenuDirs">DSR menu folders the icons are cut from (<see cref="Ds1IconFiles"/>): the mod's, then the install's.</param>
public sealed record Ds1ItemSources(IReadOnlyList<string> GameParams, string? ParamdefBnd, IReadOnlyList<string> Msgbnds, IReadOnlyList<string> MenuDirs);

/// <summary>The files <see cref="Ds2ItemCatalog"/> reads and the folders of DS2's icons (ic_NNNNNNNNNN.tpf), in priority order.</summary>
public sealed record Ds2ItemSources(IReadOnlyList<string> Regulations, IReadOnlyList<string> TextDirs, IReadOnlyList<string> IconDirs);
