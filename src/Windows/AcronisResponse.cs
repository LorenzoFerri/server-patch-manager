using System;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text.RegularExpressions;
using System.Xml;

namespace ServerPatch.Windows;

// GET /api/resource_management/v4/resource_statuses. Keep the wire format out of the domain.
[DataContract]
internal sealed class AcronisResponse
{
    [DataMember(Name = "timestamp")] public string Timestamp { get; set; }
    [DataMember(Name = "items")] public Resource[] Items { get; set; }
    [DataMember(Name = "paging")] public Pagination Paging { get; set; }

    [DataContract]
    internal sealed class Pagination
    {
        [DataMember(Name = "cursors")] public Cursors Cursors { get; set; }
    }

    [DataContract]
    internal sealed class Cursors
    {
        [DataMember(Name = "before")] public string Before { get; set; }
        [DataMember(Name = "after")] public string After { get; set; }
        [DataMember(Name = "total")] public int? Total { get; set; }
    }

    [DataContract]
    internal sealed class Resource
    {
        [DataMember(Name = "context")] public Context Context { get; set; }
        [DataMember(Name = "aggregate")] public Aggregate Aggregate { get; set; }
        [DataMember(Name = "policies")] public Policy[] Policies { get; set; }
    }

    [DataContract]
    internal sealed class Context
    {
        [DataMember(Name = "type")] public string Type { get; set; }
        [DataMember(Name = "tenant_id")] public string TenantId { get; set; }
        [DataMember(Name = "name")] public string Name { get; set; }
    }

    [DataContract]
    internal sealed class Aggregate
    {
        [DataMember(Name = "status")] public string Status { get; set; }
        [DataMember(Name = "running")] public Operation Running { get; set; }
    }

    [DataContract]
    internal sealed class Operation
    {
        [DataMember(Name = "state")] public string State { get; set; }
    }

    [DataContract]
    internal sealed class Policy
    {
        [DataMember(Name = "type")] public string Type { get; set; }
        [DataMember(Name = "last_run_time")] public string LastRun { get; set; }
        [DataMember(Name = "last_success_run_time")] public string LastSuccess { get; set; }
    }

    public static DateTimeOffset? ParseTime(string value)
    {
        // Reject ambiguous dates and unqualified local time, even on a non-Gregorian host.
        if (value == null || !Regex.IsMatch(value,
            @"\A[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(?:\.[0-9]{1,9})?(?:Z|[+-][0-9]{2}:[0-9]{2})\z"))
            return null;
        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal,
            out var instant) ? instant : null;
    }

    public static AcronisResponse Read(Stream input)
    {
        AcronisResponse page;
        try
        {
            var serializer = new DataContractJsonSerializer(typeof(AcronisResponse));
            page = (AcronisResponse)serializer.ReadObject(input);
        }
        catch (Exception error) when (error is SerializationException || error is XmlException ||
                                      error is FormatException || error is ArgumentException)
        {
            // The serializer's exception may include fragments of a customer's response.
            throw new InvalidDataException("Il documento JSON sullo stato delle risorse Acronis non è valido.");
        }

        if (page?.Items == null || page.Paging?.Cursors == null)
            throw new InvalidDataException("La risposta di Acronis sullo stato delle risorse è incompleta.");
        return page;
    }
}
