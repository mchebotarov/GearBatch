using System.Collections.Concurrent;
using Microsoft.AspNetCore.Mvc;

namespace GearBatch.src
{
    public enum JobStatus
    {
        Accepted,
        InProgress,
        Succeeded,
        Failed,
    }

    public sealed record ImportJob(
        Guid JobId,
        string SupplierId,
        string IdempotencyKey,
        JobStatus Status,
        byte[] CsvBytes
    );

    [Route("api/v1/suppliers")]
    [ApiController]
    public class SuppliersController : ControllerBase
    {
        private static readonly Dictionary<string, HashSet<string>> authClients = new()
        {
            ["ClientA"] = new() { "SA1" },
            ["ClientB"] = new() { "SA2" },
        };
        private readonly ConcurrentDictionary<Guid, ImportJob> _storedJobs;
        private static readonly object ImportCreationLock = new();

        public SuppliersController(ConcurrentDictionary<Guid, ImportJob> storedJobs)
        {
            _storedJobs = storedJobs;
        }

        [HttpPost("{suppliersId}/imports")]
        [Consumes("multipart/form-data")]
        public async Task<ActionResult> CreateImport(
            [FromRoute] string suppliersId,
            [FromForm] IFormFile? file,
            [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
            [FromHeader(Name = "X-Client-Id")] string? clientId
        )
        {
            if (
                clientId == null
                || !authClients.TryGetValue(clientId, out var suppliers)
                || !suppliers.Contains(suppliersId)
            )
            {
                return StatusCode(
                    StatusCodes.Status403Forbidden,
                    new { error = "Client does not have authorization" }
                );
            }
            if (
                string.IsNullOrEmpty(idempotencyKey)
                || idempotencyKey.Length > 64
                || idempotencyKey.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_')
            )
            {
                return BadRequest(
                    new
                    {
                        error = "Idempotency-Key must be 1 to 64 characters and contain only ASCII letters, digits, hyphens, or underscores.",
                    }
                );
            }

            var form = await Request.ReadFormAsync(HttpContext.RequestAborted);

            if (file is null || form.Files.Count != 1 || file.Name != "file" || form.Count != 0)
            {
                return BadRequest(
                    new
                    {
                        error = "Send exactly one file part named 'file' and no other form fields.",
                    }
                );
            }

            var fileName = file.FileName;

            if (
                fileName.Length is < 1 or > 120
                || fileName.Contains('/')
                || fileName.Contains('\\')
                || fileName.Any(char.IsControl)
            )
            {
                return BadRequest(new { error = "The uploaded filename is invalid." });
            }

            if (!file.FileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
            {
                return BadRequest(new { error = "The uploaded file must end in .csv." });
            }

            if (file.Length == 0)
            {
                return BadRequest(new { error = "The uploaded CSV file is empty." });
            }

            const long maxFileSizeBytes = 1024 * 1024;

            if (file.Length > maxFileSizeBytes)
            {
                return BadRequest(new { error = "The uploaded CSV file must be 1 MB or smaller." });
            }

            using var stream = new MemoryStream();
            await file.CopyToAsync(stream, HttpContext.RequestAborted);
            byte[] csvBytes = stream.ToArray();

            lock (ImportCreationLock)
            {
                var existingJob = _storedJobs.Values.FirstOrDefault(job =>
                    job.SupplierId == suppliersId && job.IdempotencyKey == idempotencyKey
                );

                if (existingJob != null)
                {
                    if (existingJob.CsvBytes.SequenceEqual(csvBytes))
                    {
                        return Accepted(new { jobId = existingJob.JobId });
                    }

                    return Conflict(
                        new
                        {
                            error = "This idempotency key was already used with different CSV contents.",
                        }
                    );
                }

                Guid jobId = Guid.NewGuid();

                var job = new ImportJob(
                    jobId,
                    suppliersId,
                    idempotencyKey,
                    JobStatus.Accepted,
                    csvBytes
                );

                if (!_storedJobs.TryAdd(jobId, job))
                {
                    return StatusCode(500, new { error = "Could not create the import job." });
                }

                return Accepted(new { jobId });
            }
        }
    }
}
