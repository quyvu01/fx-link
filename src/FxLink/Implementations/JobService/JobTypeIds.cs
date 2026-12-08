using System.Security.Cryptography;
using System.Text;

namespace FxLink.Implementations.JobService;

internal static class JobTypeIds
{
    /// <summary>Same job type gives the same id on every instance, so they share one JobType state machine instance.</summary>
    public static Guid Of(Type jobType) => new(MD5.HashData(Encoding.UTF8.GetBytes(jobType.FullName!)));
}
