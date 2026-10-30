namespace DSCollection.Launcher.Model.OneCharacter;

/// <summary>
/// The slot provisioner the launcher and <c>dsc character</c> use. Round 4 connects Core's provisioners
/// (DsrSlotProvisioner, Ds2SlotProvisioner; docs/research/provision.md) through <see cref="CoreSlotProvisioner"/>, with the
/// templates in the launcher folder (&lt;launcher folder&gt;\templates\&lt;game&gt;\slot-template.json).
/// </summary>
public static class SlotProvisioners
{
    /// <summary>An override for every caller that passes no provisioner (null, the default: <see cref="For"/> makes the Core one).</summary>
    public static ISlotProvisioner? Default { get; set; }

    /// <summary>
    /// The provisioner for a launcher folder: <see cref="Default"/> when set, else Core's provisioners with that folder's
    /// templates. A template is captured from the player's save only after the player said yes once
    /// (<see cref="CoreSlotProvisioner.ConfirmTemplate"/>), unless <paramref name="captureFromSave"/> allows it.
    /// </summary>
    public static ISlotProvisioner For(Launch.CharacterStore store, Func<Core.Model.Game, bool>? captureFromSave = null) =>
        Default ?? new CoreSlotProvisioner(CoreSlotProvisioner.TemplateRootFor(store.Directory), captureFromSave);
}
