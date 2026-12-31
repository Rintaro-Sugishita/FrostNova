using System.Globalization;
using System.Text;
using FrostNova.Core.ExcelWork.SharePoint;
using FrostNova.Core.ExcelWork.SharePoint.Host;

const string Usage = """
    frostnova-sharepoint [--lock-timeout <seconds>] [--endpoint <https address of Microsoft Graph>]
    Reads requests from the standard input and writes answers to the standard output, one JSON object per line.
    """;

var options = new SharePointOptions();
for (int i = 0; i < args.Length; i += 2)
{
    var value = i + 1 < args.Length ? args[i + 1] : "";
    if (args[i] == "--lock-timeout" && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)) options.LockTimeout = TimeSpan.FromSeconds(seconds);
    else if (args[i] == "--endpoint" && Uri.TryCreate(value, UriKind.Absolute, out var endpoint) && endpoint.Scheme == Uri.UriSchemeHttps) options.Endpoint = endpoint;
    else
    {
        Console.Error.WriteLine(Usage);
        return args[i] is "--help" or "-h" ? 0 : 2;
    }
}

var utf8 = new UTF8Encoding(false);
using var input = new StreamReader(Console.OpenStandardInput(), utf8);
await using var output = new StreamWriter(Console.OpenStandardOutput(), utf8);
await new RequestLoop(input, output, options).RunAsync();
return 0;
