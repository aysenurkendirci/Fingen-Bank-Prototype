using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Bank.Api.Security;

/// <summary>
/// Lets only an outside network in, by the key it shares with the bank and sends in a header. Customers' tokens are
/// no use on these endpoints, and the key is no use anywhere else.
/// </summary>
/// <remarks>
/// Without the key configured the endpoints do not exist (404), so a deployment without that network exposes
/// nothing. The comparison takes the same time however much of the key is right.
///
/// Known limit: a shared key in a header. A real connection would add mutual TLS and an allow-list of the network's
/// addresses in front of it.
/// </remarks>
public abstract class NetworkKeyAttribute : Attribute, IAuthorizationFilter
{
    private readonly string _configurationKey;
    private readonly string _header;
    private readonly string _network;

    protected NetworkKeyAttribute(string configurationKey, string header, string network)
    {
        _configurationKey = configurationKey;
        _header = header;
        _network = network;
    }

    public void OnAuthorization(AuthorizationFilterContext context)
    {
        var services = context.HttpContext.RequestServices;
        var configured = services.GetRequiredService<IConfiguration>()[_configurationKey];
        if (string.IsNullOrEmpty(configured))
        {
            context.Result = new NotFoundResult();
            return;
        }

        var expected = Encoding.UTF8.GetBytes(configured);
        var given = Encoding.UTF8.GetBytes(context.HttpContext.Request.Headers[_header].ToString());
        if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(given), SHA256.HashData(expected)))
        {
            services.GetRequiredService<ILogger<NetworkKeyAttribute>>()
                .LogWarning("{Network} request refused: missing or wrong key", _network);
            context.Result = new UnauthorizedResult();
        }
    }
}

/// <summary>The card processor asking about payments on the bank's cards (docs/adr/0018).</summary>
public sealed class CardNetworkKeyAttribute() : NetworkKeyAttribute("CardNetwork:ApiKey", Header, "Card network")
{
    public const string Header = "X-Card-Network-Key";
}

/// <summary>The clearing system delivering money from other banks (docs/adr/0021).</summary>
public sealed class PaymentNetworkKeyAttribute() : NetworkKeyAttribute("PaymentNetwork:ApiKey", Header, "Payment network")
{
    public const string Header = "X-Payment-Network-Key";
}
