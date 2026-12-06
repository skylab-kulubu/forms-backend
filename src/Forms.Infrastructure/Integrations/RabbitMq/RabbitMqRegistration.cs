using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Skylab.Forms.Infrastructure.Outbox;

namespace Skylab.Forms.Infrastructure.Integrations.RabbitMq;

/// <summary>
/// Ayarlar kök düzeyde, öbür servislerin RabbitMQ ayarlarıyla aynı adlarla okunur; dağıtımın gece parola dönüşü
/// login'i bu adlardan bulur.
/// </summary>
internal sealed class RabbitMqOptions
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 5672;
    public string VirtualHost { get; set; } = "";
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public string Tls { get; set; } = "";
    public string CaCertFile { get; set; } = "";

    public bool UseTls => Tls == "true";

    /// <summary>
    /// CA dosyasındaki sertifikalar; dosya okunamıyorsa ya da sertifika yoksa boş. Her bağlantıda yeniden okunur, yerinde
    /// değişen dosya yeniden başlatmadan alınır.
    /// </summary>
    public static X509Certificate2Collection ReadCa(string file)
    {
        var roots = new X509Certificate2Collection();
        try
        {
            roots.ImportFromPemFile(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            roots.Clear();
        }

        return roots;
    }
}

public static class RabbitMqRegistration
{
    public static IServiceCollection AddRabbitMq(this IServiceCollection services, IConfiguration configuration)
    {
        if (string.IsNullOrWhiteSpace(configuration["RABBITMQ_HOST"]))
        {
            services.AddSingleton(new IntegrationNotice(LogLevel.Warning,
                "RABBITMQ_HOST boş: RabbitMQ kapalı; olaylar yayımlanmıyor, giden kutusunda yedi gün bekliyor"));

            return services;
        }

        services.AddOptions<RabbitMqOptions>()
            .Configure<IConfiguration>((rabbit, config) =>
            {
                rabbit.Host = config["RABBITMQ_HOST"]?.Trim() ?? "";
                rabbit.Tls = config["RABBITMQ_TLS"]?.Trim().ToLowerInvariant() ?? "";
                rabbit.Port = config.GetValue("RABBITMQ_PORT", rabbit.UseTls ? 5671 : 5672);
                rabbit.VirtualHost = config["RABBITMQ_VHOST"]?.Trim() ?? "";
                rabbit.Username = config["RABBITMQ_USERNAME"]?.Trim() ?? "";
                rabbit.Password = config["RABBITMQ_PASSWORD"] ?? "";
                rabbit.CaCertFile = config["RABBITMQ_CA_CERT_FILE"]?.Trim() ?? "";
            })
            .Validate(rabbit => rabbit.Port is > 0 and <= ushort.MaxValue, "RABBITMQ_PORT must be the broker's AMQP port, like 5672.")
            .Validate(rabbit => rabbit.Tls is "" or "false" or "true", "RABBITMQ_TLS must be true or false.")
            .Validate(rabbit => !rabbit.UseTls || rabbit.Port != 5672, "RABBITMQ_PORT=5672 is plain AMQP's port; with RABBITMQ_TLS=true leave it unset (5671) or set the broker's TLS port.")
            .Validate(rabbit => !rabbit.UseTls || rabbit.CaCertFile.Length == 0 || RabbitMqOptions.ReadCa(rabbit.CaCertFile).Count > 0, "RABBITMQ_CA_CERT_FILE must be a readable PEM file of the CA certificates trusted for the broker.")
            .Validate(rabbit => rabbit.VirtualHost.Length > 0, "RABBITMQ_VHOST must name the virtual host Forms publishes in.")
            .Validate(rabbit => rabbit.Username.Length > 0 && rabbit.Password.Length > 0, "RABBITMQ_USERNAME and RABBITMQ_PASSWORD must hold Forms' RabbitMQ login while RABBITMQ_HOST is set.")
            .ValidateOnStart();

        services.AddSingleton<IOutboxHandler, RabbitMqEventPublisher>();

        return services;
    }
}
