using System;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;

namespace ServerPatch.Core;

// Only the last displayed snapshot may be submitted, once, by this application instance.
// Keep the approval in memory. A DTO returned to the view is never executed directly.
internal sealed class PlanReview
{
    private readonly byte[] plan;
    private readonly byte[] profile;

    internal PlanReview(Job preview, Settings settings)
    {
        plan = Encode(preview);
        profile = Encode(settings);
    }

    private static byte[] Encode<T>(T value)
    {
        using var bytes = new MemoryStream();
        new DataContractSerializer(typeof(T)).WriteObject(bytes, value);
        return bytes.ToArray();
    }

    public Job Restore(Job preview, Settings settings)
    {
        Safety.Require(plan.SequenceEqual(Encode(preview)) && profile.SequenceEqual(Encode(settings)),
            "L’anteprima o le impostazioni sono cambiate. Verifica di nuovo il piano.");
        using var bytes = new MemoryStream(plan);
        return (Job)new DataContractSerializer(typeof(Job)).ReadObject(bytes);
    }
}
