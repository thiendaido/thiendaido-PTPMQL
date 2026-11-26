using MailKit;
using MailKit.Security;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.Extensions.Options;
using MimeKit;

namespace DemoMVC.Services;

public sealed class EmailSender(IOptions<SmtpOptions> options) : IEmailSender
{
    public async Task SendEmailAsync(string email, string subject, string htmlMessage)
    {
        var settings = options.Value;
        if (string.IsNullOrWhiteSpace(settings.Host)
            || settings.Port is < 1 or > 65535
            || string.IsNullOrWhiteSpace(settings.FromEmail))
        {
            throw new InvalidOperationException(
                "Cấu hình SMTP chưa đầy đủ. Hãy thiết lập Smtp:Host, Smtp:Port và Smtp:FromEmail.");
        }

        if (string.IsNullOrWhiteSpace(settings.UserName) != string.IsNullOrWhiteSpace(settings.Password))
        {
            throw new InvalidOperationException("Smtp:UserName và Smtp:Password phải được cấu hình cùng nhau.");
        }

        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(settings.FromName, settings.FromEmail));
        message.To.Add(MailboxAddress.Parse(email));
        message.Subject = subject;
        message.Body = new BodyBuilder { HtmlBody = htmlMessage }.ToMessageBody();

        using var client = new MailKit.Net.Smtp.SmtpClient();
        var socketOptions = settings.UseSslOnConnect
            ? SecureSocketOptions.SslOnConnect
            : SecureSocketOptions.StartTls;

        await client.ConnectAsync(settings.Host, settings.Port, socketOptions);
        if (!string.IsNullOrWhiteSpace(settings.UserName))
        {
            await client.AuthenticateAsync(settings.UserName, settings.Password);
        }

        await client.SendAsync(message);
        await client.DisconnectAsync(true);
    }
}
