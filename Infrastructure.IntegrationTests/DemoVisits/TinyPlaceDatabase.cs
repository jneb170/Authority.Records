using System.Net;
using System.Text;

namespace Infrastructure.IntegrationTests.DemoVisits;

/// <summary>
/// A database of places as DB-IP publishes one (the MaxMind DB format, version 2.0), holding a few addresses' networks: a search tree of
/// 24-bit records over IPv6, IPv4 under <c>::/96</c>, then the entries, then the metadata.
/// </summary>
internal static class TinyPlaceDatabase
{
    /// <param name="places">A network, as "8.8.8.0/24", with its city, region and country; null leaves a part out, as the real file does.</param>
    public static byte[] Of(params (string Network, string? City, string? Region, string? Country)[] places)
    {
        // Each node: its two records, a node's number, or an entry's place among the data as -1 - place; null for nothing.
        var nodes = new List<int?[]> { new int?[2] };
        var data = new MemoryStream();
        foreach (var (network, city, region, country) in places)
        {
            var at = (int)data.Length;
            data.Write(Entry(city, region, country));
            Insert(nodes, IPNetwork.Parse(network), -1 - at);
        }

        var file = new MemoryStream();
        foreach (var record in nodes.SelectMany(n => n))
        {
            var value = record switch { null => nodes.Count, < 0 => nodes.Count + 16 + (-1 - record.Value), _ => record.Value };
            file.Write([(byte)(value >> 16), (byte)(value >> 8), (byte)value]);
        }
        file.Write(new byte[16]);
        file.Write(data.ToArray());
        file.Write([0xAB, 0xCD, 0xEF, .. "MaxMind.com"u8]);
        file.Write(Map(
            ("node_count", Number(6, nodes.Count)), ("record_size", Number(5, 24)), ("ip_version", Number(5, 6)),
            ("database_type", Text("DBIP-City-Lite")), ("languages", List(Text("en"))),
            ("binary_format_major_version", Number(5, 2)), ("binary_format_minor_version", Number(5, 0)),
            ("build_epoch", [4, 9 - 7, .. Bytes(1_795_000_000)]), ("description", Map(("en", Text("Test"))))));
        return file.ToArray();
    }

    private static void Insert(List<int?[]> nodes, IPNetwork network, int entry)
    {
        var bytes = network.BaseAddress.GetAddressBytes();
        var v4 = bytes.Length == 4;
        var bits = new byte[16];
        bytes.CopyTo(bits, v4 ? 12 : 0);
        var length = network.PrefixLength + (v4 ? 96 : 0);
        var node = 0;
        for (var i = 0; i < length; i++)
        {
            var side = (bits[i / 8] >> (7 - i % 8)) & 1;
            if (i == length - 1)
            {
                nodes[node][side] = entry;
                return;
            }
            if (nodes[node][side] is not { } next)
            {
                next = nodes.Count;
                nodes[node][side] = next;
                nodes.Add(new int?[2]);
            }
            node = next;
        }
    }

    private static byte[] Entry(string? city, string? region, string? country)
    {
        var parts = new List<(string, byte[])>();
        if (city is not null)
            parts.Add(("city", Named(city)));
        if (country is not null)
            parts.Add(("country", Named(country)));
        if (region is not null)
            parts.Add(("subdivisions", List(Named(region))));
        return Map([.. parts]);
    }

    private static byte[] Named(string name) => Map(("names", Map(("en", Text(name)))));

    private static byte[] Map(params (string Key, byte[] Value)[] pairs) => [(byte)(7 << 5 | pairs.Length), .. pairs.SelectMany(p => (byte[])[.. Text(p.Key), .. p.Value])];

    /// <summary>A list of one: an extended type (11), whose second byte is the type less seven.</summary>
    private static byte[] List(byte[] only) => [1, 11 - 7, .. only];

    private static byte[] Text(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        return bytes.Length < 29 ? [(byte)(2 << 5 | bytes.Length), .. bytes] : [2 << 5 | 29, (byte)(bytes.Length - 29), .. bytes];
    }

    private static byte[] Number(int type, int value)
    {
        var bytes = Bytes(value);
        return [(byte)(type << 5 | bytes.Length), .. bytes];
    }

    private static byte[] Bytes(int value) =>
        [.. new[] { (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value }.SkipWhile(b => b == 0)];
}
