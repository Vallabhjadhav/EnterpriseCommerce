using System.Net;

namespace PaymentService.Infrastructure.Providers;

public static class EmailHtmlEncoder
{
    public static string Encode(string value) =>
        WebUtility.HtmlEncode(value);
}
