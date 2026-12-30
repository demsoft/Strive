using Microsoft.Extensions.Options;
using MongoDB.Driver;

namespace Strive.Infrastructure.Data
{
    public abstract class MongoRepo<T>
    {
        protected readonly IMongoCollection<T> Collection;
        protected readonly MongoClient MongoClient;

        protected MongoRepo(IOptions<MongoDbOptions> options)
        {
            MongoClient = new MongoClient(options.Value.ConnectionString);
            var database = MongoClient.GetDatabase(options.Value.DatabaseName);
            // a settings file written before a store existed does not name its collection: it then goes by its own name
            Collection = database.GetCollection<T>(options.Value.CollectionNames.TryGetValue(typeof(T).Name, out var name)
                ? name
                : typeof(T).Name);
        }
    }
}