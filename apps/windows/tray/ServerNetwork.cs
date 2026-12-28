// SlopTank modification notice: added or changed by SlopTank on 2026-12-28.
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Xml.Linq;

namespace Showcellar.Windows;

internal sealed class ServerNetwork
{
    private const int DefaultPort = 8096;

    private ServerNetwork(string host, int port, string basePath)
    {
        Address = new UriBuilder("http", host, port, basePath.Trim('/') + "/").Uri;
    }

    public Uri Address { get; }
    public Uri Library => new Uri(Address, "web/index.html");

    public static ServerNetwork Prepare(string path)
    {
        if (!File.Exists(path))
        {
            var port = Enumerable.Range(DefaultPort, 101).FirstOrDefault(CanListen);
            if (port == 0)
            {
                throw new IOException("No HTTP port is available between 8096 and 8196.");
            }

            if (port != DefaultPort)
            {
                new XDocument(new XElement("NetworkConfiguration", new XElement("InternalHttpPort", port))).Save(path);
            }
        }

        return Read(path);
    }

    public static ServerNetwork Read(string path)
    {
        if (!File.Exists(path))
        {
            return new ServerNetwork("127.0.0.1", DefaultPort, "");
        }

        var configuration = XDocument.Load(path).Root;
        if (configuration == null || configuration.Name.LocalName != "NetworkConfiguration")
        {
            throw new InvalidDataException($"Invalid network settings in {path}.");
        }

        var port = (int?)configuration.Element("InternalHttpPort") ?? DefaultPort;
        if (port < 1 || port > 65535)
        {
            throw new InvalidDataException($"Invalid HTTP port in {path}.");
        }

        var host = configuration.Element("LocalNetworkAddresses")?.Elements()
            .Select(element => element.Value.Trim())
            .FirstOrDefault(value => IPAddress.TryParse(value, out var address)
                && !address.Equals(IPAddress.Any) && !address.Equals(IPAddress.IPv6Any));
        var ipv4 = (bool?)configuration.Element("EnableIPv4") ?? true;
        return new ServerNetwork(host ?? (ipv4 ? "127.0.0.1" : "[::1]"), port,
            (string)configuration.Element("BaseUrl") ?? "");
    }

    private static bool CanListen(int port)
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetworkV6, SocketType.Stream, ProtocolType.Tcp);
            socket.DualMode = true;
            socket.ExclusiveAddressUse = true;
            socket.Bind(new IPEndPoint(IPAddress.IPv6Any, port));
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }
}
