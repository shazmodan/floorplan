// Clients of databases and storage: each call that runs a command is an exit point.
using Azure.Storage.Blobs;
using MongoDB.Driver;
using StackExchange.Redis;

var redis = await ConnectionMultiplexer.ConnectAsync("localhost");
await new CSharp.Clients.Caching.Cache(redis).Remember("greeting", "hello");
CSharp.Clients.Caching.Cache.Listen(redis);
await new CSharp.Clients.Documents.Store(new MongoClient("mongodb://localhost")).Save("doc");
await new CSharp.Clients.Files.Archive(new BlobContainerClient("UseDevelopmentStorage=true", "files")).Keep("a.txt");

namespace CSharp.Clients.Caching
{
    public class Cache(IConnectionMultiplexer redis)
    {
        public async Task Remember(string key, string value)
        {
            var db = redis.GetDatabase();
            await db.StringSetAsync(key, value);
            await db.PublishAsync(RedisChannel.Literal("cache"), key);
        }

        public string? Recall(string key) => redis.GetDatabase().StringGet(key);

        // A constant key: the string converted to a RedisKey.
        public long Visit() => redis.GetDatabase().StringIncrement("visits");

        // Redis pub/sub: the handler runs for each message on the channel.
        public static void Listen(IConnectionMultiplexer redis) =>
            redis.GetSubscriber().Subscribe(RedisChannel.Literal("cache"), (_, message) => File.AppendAllText("cache.log", message.ToString()));
    }
}

namespace CSharp.Clients.Documents
{
    public class Doc
    {
        public string Name { get; set; } = "";
    }

    public class Store(IMongoClient client)
    {
        private IMongoCollection<Doc> Docs => client.GetDatabase("shop").GetCollection<Doc>("docs");

        public Task Save(string name) => Docs.InsertOneAsync(new Doc { Name = name });

        public Task<List<Doc>> Named(string name) => Docs.Find(d => d.Name == name).ToListAsync();

        public Task<DeleteResult> Forget(string name) => Docs.DeleteOneAsync(d => d.Name == name);
    }
}

namespace CSharp.Clients.Catalog
{
    using Refit;

    public record Product(string Id, string Name);

    // Refit: each method the interface declares with a verb attribute is an HTTP call to its path.
    public interface ICatalogApi
    {
        [Get("/products/{id}")]
        Task<Product> GetProduct(string id);

        [Post("/products")]
        Task AddProduct([Body] Product product);
    }

    public class Products(ICatalogApi api)
    {
        public Task<Product> Find(string id) => api.GetProduct(id);

        public Task Add(string name) => api.AddProduct(new Product(Guid.NewGuid().ToString(), name));

        public static ICatalogApi Connect() => RestService.For<ICatalogApi>("https://catalog.example.org");
    }
}

namespace CSharp.Clients.Chat
{
    using Microsoft.AspNetCore.SignalR.Client;

    // A SignalR client: the server invokes the handlers registered with On, and the client calls the hub's methods.
    public class Room
    {
        private readonly HubConnection connection = new HubConnectionBuilder().WithUrl("https://chat.example.org/hubs/chat").Build();

        public void Listen() => connection.On<string>("received", message => File.AppendAllText("chat.log", message));

        public Task Say(string text) => connection.InvokeAsync("Send", text);
    }
}

namespace CSharp.Clients.GitHub
{
    using Microsoft.Extensions.DependencyInjection;

    // A typed HTTP client: AddHttpClient gives it an HttpClient with a base address, and its relative URLs are under it.
    public class GitHubClient(HttpClient http)
    {
        public Task<string> Repo(string name) => http.GetStringAsync($"repos/{name}");

        public Task<string> Zen() => http.GetStringAsync("zen");
    }

    // A named client: the factory makes it by the name it was registered with.
    public class Status(IHttpClientFactory factory)
    {
        public Task<string> Check() => factory.CreateClient("status").GetStringAsync("health");
    }

    public static class Setup
    {
        public static void Configure(IServiceCollection services)
        {
            services.AddHttpClient<GitHubClient>(c => c.BaseAddress = new Uri("https://api.github.com/"));
            services.AddHttpClient("status", c => c.BaseAddress = new Uri("https://status.example.org/"));
        }
    }
}

namespace CSharp.Clients.Notifications
{
    // Email: MailKit over SMTP, SendGrid over HTTP.
    public static class Mail
    {
        public static async Task Smtp(MimeKit.MimeMessage message)
        {
            using var smtp = new MailKit.Net.Smtp.SmtpClient();
            await smtp.ConnectAsync("smtp.example.org", 587);
            await smtp.SendAsync(message);
        }

        // Over a stream the application opened: the host is the second argument.
        public static async Task Tunnelled(Stream tunnel, MimeKit.MimeMessage message)
        {
            using var smtp = new MailKit.Net.Smtp.SmtpClient();
            await smtp.ConnectAsync(tunnel, "relay.example.org", 25);
            await smtp.SendAsync(message);
        }

        // Reading mail: IMAP connected by URI, POP3 by host.
        public static async Task<int> Unread()
        {
            using var imap = new MailKit.Net.Imap.ImapClient();
            await imap.ConnectAsync(new Uri("imaps://imap.example.org"));
            await imap.Inbox.OpenAsync(MailKit.FolderAccess.ReadOnly);
            var unread = await imap.Inbox.SearchAsync(MailKit.Search.SearchQuery.NotSeen);
            return unread.Count;
        }

        public static async Task<MimeKit.MimeMessage> Latest()
        {
            using var pop = new MailKit.Net.Pop3.Pop3Client();
            await pop.ConnectAsync("pop.example.org", 995, MailKit.Security.SecureSocketOptions.SslOnConnect);
            return await pop.GetMessageAsync(0);
        }

        public static Task<SendGrid.Response> Grid(SendGrid.Helpers.Mail.SendGridMessage message) =>
            new SendGrid.SendGridClient("key").SendEmailAsync(message);
    }
}

namespace CSharp.Clients.Files
{
    public class Archive(BlobContainerClient container)
    {
        public async Task Keep(string path)
        {
            await using var file = File.OpenRead(path);
            await container.UploadBlobAsync("archive/" + Path.GetFileName(path), file);
        }

        public Task<Azure.Response<Azure.Storage.Blobs.Models.BlobDownloadResult>> Fetch(string name) =>
            container.GetBlobClient(name).DownloadContentAsync();
    }
}
