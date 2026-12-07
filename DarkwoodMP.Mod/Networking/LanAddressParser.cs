using System;
using System.Net;
using System.Net.Sockets;

namespace DWMPHorde.Networking
{
    /// <summary>
    /// Parses user-entered LAN join targets (IPv4, hostname, IPv6, with optional :port)
    /// and resolves hostnames with specific user-facing errors.
    /// </summary>
    public static class LanAddressParser
    {
        public static bool TryParse(string raw, int defaultPort, out string host, out int port, out string error)
        {
            host = "127.0.0.1";
            port = defaultPort;
            error = null;

            string text = (raw ?? "").Trim();
            if (string.IsNullOrEmpty(text))
                return true;

            if (text.IndexOfAny(new[] { ' ', '\t', '\r', '\n' }) >= 0)
            {
                error = "Address cannot contain spaces";
                return false;
            }

            if (text.StartsWith("[", StringComparison.Ordinal))
            {
                int close = text.IndexOf(']');
                if (close < 0)
                {
                    error = "Invalid IPv6 address (missing closing bracket)";
                    return false;
                }
                string inner = text.Substring(1, close - 1).Trim();
                if (string.IsNullOrEmpty(inner) || !IPAddress.TryParse(inner, out _))
                {
                    error = "Invalid IPv6 address";
                    return false;
                }
                string rest = text.Substring(close + 1);
                if (rest.Length > 0)
                {
                    if (!rest.StartsWith(":", StringComparison.Ordinal) || !TryParsePort(rest.Substring(1), out port))
                    {
                        error = "Invalid port in address (use 1-65535)";
                        return false;
                    }
                }
                host = inner;
                return true;
            }

            int firstColon = text.IndexOf(':');
            int lastColon = text.LastIndexOf(':');
            if (firstColon >= 0 && firstColon == lastColon)
            {
                string hostPart = text.Substring(0, firstColon).Trim();
                string portPart = text.Substring(firstColon + 1).Trim();
                if (string.IsNullOrEmpty(hostPart))
                {
                    error = "Enter an address before the port";
                    return false;
                }
                if (!TryParsePort(portPart, out port))
                {
                    error = "Invalid port in address (use 1-65535)";
                    return false;
                }
                text = hostPart;
            }
            else if (firstColon >= 0)
            {
                // Multiple colons without brackets: only valid as a bare IPv6 literal.
                if (!IPAddress.TryParse(text, out _))
                {
                    error = "Invalid address";
                    return false;
                }
                host = text;
                return true;
            }

            if (IPAddress.TryParse(text, out _))
            {
                host = text;
                return true;
            }

            if (Uri.CheckHostName(text) == UriHostNameType.Unknown)
            {
                error = "Invalid address or hostname";
                return false;
            }

            host = text;
            return true;
        }

        public static bool TryResolve(string host, out string resolvedAddress, out string error)
        {
            resolvedAddress = host;
            error = null;
            if (string.IsNullOrWhiteSpace(host))
            {
                resolvedAddress = "127.0.0.1";
                return true;
            }

            if (IPAddress.TryParse(host, out _))
                return true;

            try
            {
                IPAddress[] addresses = Dns.GetHostAddresses(host);
                if (addresses == null || addresses.Length == 0)
                {
                    error = "Could not resolve hostname: " + host;
                    return false;
                }
                for (int i = 0; i < addresses.Length; i++)
                {
                    if (addresses[i].AddressFamily == AddressFamily.InterNetwork)
                    {
                        resolvedAddress = addresses[i].ToString();
                        return true;
                    }
                }
                resolvedAddress = addresses[0].ToString();
                return true;
            }
            catch (Exception)
            {
                error = "Could not resolve hostname: " + host;
                return false;
            }
        }

        private static bool TryParsePort(string text, out int port)
        {
            port = 0;
            if (string.IsNullOrEmpty(text))
                return false;
            return int.TryParse(text, out port) && port >= 1 && port <= 65535;
        }
    }
}
