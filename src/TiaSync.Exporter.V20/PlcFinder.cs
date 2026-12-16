using System.Collections.Generic;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.SW;

namespace TiaSync.Exporter;

/// <summary>Findet alle PLC-Softwares im Projekt, auch in Geräteordnern.</summary>
internal static class PlcFinder
{
    public static IEnumerable<PlcSoftware> Find(Project project)
    {
        foreach (Device device in project.Devices)
            foreach (var plc in FromItems(device.DeviceItems))
                yield return plc;

        foreach (DeviceUserGroup group in project.DeviceGroups)
            foreach (var plc in FromGroup(group))
                yield return plc;
    }

    private static IEnumerable<PlcSoftware> FromGroup(DeviceUserGroup group)
    {
        foreach (Device device in group.Devices)
            foreach (var plc in FromItems(device.DeviceItems))
                yield return plc;

        foreach (DeviceUserGroup sub in group.Groups)
            foreach (var plc in FromGroup(sub))
                yield return plc;
    }

    private static IEnumerable<PlcSoftware> FromItems(DeviceItemComposition items)
    {
        foreach (DeviceItem item in items)
        {
            var container = item.GetService<SoftwareContainer>();
            if (container?.Software is PlcSoftware plc)
                yield return plc;

            foreach (var nested in FromItems(item.DeviceItems))
                yield return nested;
        }
    }
}
