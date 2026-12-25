using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Bank.Api.Security;

/// <summary>
/// Lets only the card processor in: it sends the key it shares with the bank in <see cref="Header"/>. Customers'
/// tokens are no use here, and the key is no use anywhere else.
/// </summary>
/// <remarks>
/// Without <c>CardNetwork:ApiKey</c> configured the endpoints do not exist (404), so a deployment that has no
/// processor exposes nothing. The comparison takes the same time however much of the key is right.
///
/// Known limit: a shared key in a header. A real scheme connection would add mutual TLS and an allow-list of the
/// processor's addresses in front of it.
/// </remarks>
public sealed class CardNetworkKeyAttribute : Attribute, IAuthorizationFilter
{
    public const string Header = "X-Card-Network-Key";

    public void OnAuthorization(AuthorizationFilterContext context)
    {
        var configured = context.HttpContext.RequestServices.GetRequiredService<IConfiguration>()["CardNetwork:ApiKey"];
        if (string.IsNullOrEmpty(configured))
        {
            context.Result = new NotFoundResult();
            return;
        }

        var expected = Encoding.UTF8.GetBytes(configured);
        var given = Encoding.UTF8.GetBytes(context.HttpContext.Request.Headers[Header].ToString());
        if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(given), SHA256.HashData(expected)))
        {
            context.HttpContext.RequestServices.GetRequiredService<ILogger<CardNetworkKeyAttribute>>()
                .LogWarning("Card network request refused: missing or wrong key");
            context.Result = new UnauthorizedResult();
        }
    }
}
