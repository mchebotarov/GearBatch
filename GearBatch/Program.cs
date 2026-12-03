using System.Collections.Concurrent;
using GearBatch.src;

namespace GearBatch
{
    public class Program
    {
        public static void Main(string[] args)
        {
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddSingleton<ConcurrentDictionary<Guid, ImportJob>>();
            builder.Services.AddHostedService<ImportWorker>();
            builder.Services.AddControllers();
            var app = builder.Build();

            app.MapControllers();

            app.Run();
        }
    }
}
