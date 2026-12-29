using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Amethyst.Core.Gpu;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Power;
using Amethyst.Core.SystemInfo;

namespace Amethyst.Core.Checkup;

/// <summary>What decides which settings fit this PC. Detected before anything is recommended or applied.</summary>
public sealed record HardwareProfile
{
    public string CpuName { get; init; } = "";
    /// <summary>"AMD", "Intel" or empty.</summary>
    public string CpuVendor { get; init; } = "";
    /// <summary>Performance and efficiency cores. Null when Windows didn't say.</summary>
    public bool? Hybrid { get; init; }
    public IReadOnlyList<GpuAdapter> Gpus { get; init; } = [];
    public bool Battery { get; init; }
    public bool VirtualMachine { get; init; }
    public bool HardDisk { get; init; }
    public bool Nvme { get; init; }
    /// <summary>False when the drives couldn't be listed, so <see cref="HardDisk"/> and <see cref="Nvme"/> mean nothing.</summary>
    public bool DisksKnown { get; init; } = true;
    public bool Ethernet { get; init; }
    public bool WiFi { get; init; }

    /// <summary>
    /// Ryzen X3D processors with 3D V-Cache on one of two chiplets. Windows keeps games on the right one by parking the
    /// other, which only works with the Balanced plan.
    /// </summary>
    public bool DualX3D => Regex.IsMatch(CpuName, @"(7900|7950|9900|9950)X3D|(7945|9955)HX3D", RegexOptions.IgnoreCase);
    public bool Has(GpuVendor vendor) => Gpus.Any(g => g.Vendor == vendor);
    public bool NeedsBalancedPlan => DualX3D || Hybrid == true || Battery;

    /// <summary>The names playbooks use for hardware conditions, answered for this PC. Null for a name Amethyst doesn't know or can't tell.</summary>
    public bool? Meets(string condition) => condition.ToLowerInvariant() switch
    {
        "desktop" => !Battery, "laptop" or "battery" => Battery, "physical" => !VirtualMachine,
        "gpu" => Has(GpuVendor.Nvidia) || Has(GpuVendor.Amd) || Has(GpuVendor.Intel),
        "nvidia" => Has(GpuVendor.Nvidia), "amdgpu" => Has(GpuVendor.Amd), "amdcpu" => CpuVendor == "AMD", "intelcpu" => CpuVendor == "Intel",
        "hybrid" => Hybrid, "not-dualx3d" => !DualX3D, "hdd" => DisksKnown ? HardDisk : null, "nvme" => DisksKnown ? Nvme : null,
        "ethernet" => Ethernet, "wifi" => WiFi, _ => null,
    };

    public static string Explain(string condition) => condition.ToLowerInvariant() switch
    {
        "desktop" => "Only for PCs without a battery", "laptop" or "battery" => "Only for PCs with a battery", "physical" => "Not for virtual machines", "gpu" => "Needs a graphics card with its own driver",
        "nvidia" => "Only for NVIDIA graphics", "amdgpu" => "Only for AMD graphics", "amdcpu" => "Only for AMD processors", "intelcpu" => "Only for Intel processors",
        "hybrid" => "Only for processors with performance and efficiency cores", "not-dualx3d" => "Not for Ryzen X3D processors with two chiplets", "hdd" => "Needs a hard disk",
        "nvme" => "Needs an NVMe drive", "ethernet" => "Needs a wired network adapter", "wifi" => "Needs a Wi-Fi adapter", _ => $"Condition '{condition}'",
    };

    public static HardwareProfile Detect()
    {
        bool hdd = false, nvme = false, disks = true, ethernet = false, wifi = false;
        try
        {
            var all = StorageDevices.List();
            hdd = all.Any(d => d.Kind.Contains("HDD", StringComparison.OrdinalIgnoreCase) || d.Kind.Contains("hard", StringComparison.OrdinalIgnoreCase));
            nvme = all.Any(d => d.Bus.Contains("NVMe", StringComparison.OrdinalIgnoreCase));
            disks = all.Count > 0;
        }
        catch (Exception ex) { disks = false; Log.Warn("Hardware profile, drives: " + ex.Message); }
        try
        {
            // Virtual switches and VPN adapters call themselves Ethernet too; real ones sit on a bus.
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211) wifi = true;
                else if (n.NetworkInterfaceType == NetworkInterfaceType.Ethernet && !Regex.IsMatch(n.Description, "virtual|vpn|tap|tunnel|loopback|bluetooth|hyper-v|wintun|wireguard", RegexOptions.IgnoreCase)) ethernet = true;
            }
        }
        catch (Exception ex) { Log.Warn("Hardware profile, network: " + ex.Message); }
        var model = Hardware.Bios("SystemManufacturer") + " " + Hardware.Bios("SystemProductName");
        return new HardwareProfile
        {
            CpuName = Hardware.CpuName, CpuVendor = Bios.BiosHardware.VendorName(Hardware.CpuVendorId) is "AMD" or "Intel" ? Bios.BiosHardware.VendorName(Hardware.CpuVendorId) : "",
            Hybrid = ReadHybrid(), Gpus = GpuDetection.Adapters(), Battery = PowerService.HasBattery,
            VirtualMachine = Regex.IsMatch(model, "Virtual|VMware|KVM|QEMU|Xen|Parallels", RegexOptions.IgnoreCase),
            HardDisk = hdd, Nvme = nvme, DisksKnown = disks, Ethernet = ethernet, WiFi = wifi,
        };
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetLogicalProcessorInformationEx(int relationship, byte[]? buffer, ref uint length);

    /// <summary>Hybrid when the cores don't all report the same efficiency class.</summary>
    private static bool? ReadHybrid()
    {
        uint size = 0;
        GetLogicalProcessorInformationEx(0, null, ref size);
        if (size == 0) return null;
        var buffer = new byte[size];
        if (!GetLogicalProcessorInformationEx(0, buffer, ref size)) return null;
        var classes = new HashSet<byte>();
        for (var at = 0; at + 10 <= size;)
        {
            var length = BitConverter.ToInt32(buffer, at + 4);
            if (length < 10) break;
            classes.Add(buffer[at + 9]); // PROCESSOR_RELATIONSHIP.EfficiencyClass, after Relationship, Size and Flags
            at += length;
        }
        return classes.Count > 1;
    }
}
