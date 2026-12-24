// SPDX-License-Identifier: AGPL-3.0-or-later

namespace Content.Shared.Body;

public sealed partial class OrganCategoryPrototype
{
    /// <summary>
    /// If set, group surgeries for this category under implants using this localized device name.
    /// </summary>
    [DataField]
    public LocId? SurgeryImplantName { get; private set; }
}
