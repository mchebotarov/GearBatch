using System.Collections.Concurrent;

namespace GearBatch.src
{
    public sealed class ImportWorker : BackgroundService
    {
        private readonly ConcurrentDictionary<Guid, ImportJob> _storedJobs;
        private readonly ILogger<ImportWorker> _logger;

        public ImportWorker(
            ConcurrentDictionary<Guid, ImportJob> storedJobs,
            ILogger<ImportWorker> logger
        )
        {
            _storedJobs = storedJobs;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                foreach (var job in _storedJobs.Values)
                {
                    if (job.Status != JobStatus.Accepted)
                    {
                        continue;
                    }

                    var claimed = job with { Status = JobStatus.InProgress };

                    if (!_storedJobs.TryUpdate(job.JobId, claimed, job))
                    {
                        continue;
                    }

                    using var stream = new MemoryStream(claimed.CsvBytes, writable: false);
                    using var reader = new StreamReader(stream);

                    var header = reader.ReadLine();
                    var firstDataRow = reader.ReadLine();

                    var status =
                        !string.IsNullOrWhiteSpace(header)
                        && !string.IsNullOrWhiteSpace(firstDataRow)
                            ? JobStatus.Succeeded
                            : JobStatus.Failed;

                    var finished = claimed with { Status = status };

                    if (_storedJobs.TryUpdate(job.JobId, finished, claimed))
                    {
                        _logger.LogInformation(
                            "Import job {JobId} reached {Status}",
                            job.JobId,
                            status
                        );
                    }
                }

                await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
            }
        }
    }
}
