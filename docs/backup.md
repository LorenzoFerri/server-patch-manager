# Check a server's Acronis backup

The optional check reads Acronis Cyber Protect Cloud resource status. It cannot start a backup, inspect archive contents or test a restore. Verify the recovery point, destination and restore procedure before you approve maintenance.

Use **Server → Aggiorna dati** and check the machine name. Open **Server → Verifica Acronis**. Enter the exact tenant ID reported in `context.tenant_id` and a maximum backup age from 1 to 168 hours. The default is 24 hours. The check accepts a numeric ID or UUID and compares it directly with the response. A UUID used for authentication may differ from a numeric tenant ID in the response.

## Check online

1. Obtain a short-lived bearer token through your organization's approved Acronis authentication process. Limit its access to the customer tenant and resource reads (`urn:acronis.com::resource_management::read`). Check the [access policies of the issuing API client](https://developer.acronis.com/doc/introduction/access-model.html). The manager cannot narrow an overprivileged token.
2. Enter the **Nome host del data center** assigned to that tenant. Verify it independently before entering credentials. The manager accepts a single DNS label under `acronis.cloud` or `acronis.com`, such as [eu2.acronis.cloud](https://developer.acronis.com/doc/outbound/apis/api-library/resource-policy/resources/fetching-protection-status-of-resources.html) or [eu2-cloud.acronis.com](https://developer.acronis.com/doc/resource-policy-management/v4/guide/resources/fetching-protection-status-of-resources.html). Enter the host alone. Custom domains, IP addresses, extra labels, ports and paths are unsupported. The domain check cannot verify which region belongs to your tenant.
3. Paste only the access token into **Token temporaneo di sola lettura**. Keep passwords, refresh tokens and API client secrets out of the application. Select **Verifica tramite API**. For expired credentials, obtain a new short-lived token. For access denied, check the tenant, data center and permissions.

The adapter makes HTTPS GET requests to the selected host, disables redirects and follows `paging.cursors.after` there. It requests 100 machines per page. It checks every page for duplicate names, rejects repeated cursors and checks the total count when provided. A response page is limited to 8 MiB.

## Import a response on an offline server

1. On a trusted connected computer, use your authenticated API client to request the [v4 resource status endpoint](https://developer.acronis.com/doc/resource-policy-management/v4/reference/openapi.json). Substitute the assigned host and tenant in this request.

   ~~~http
   GET https://<data-center-host>/api/resource_management/v4/resource_statuses?type=resource.machine&tenant_id=<tenant-id>&limit=100
   ~~~

2. Save just the complete HTTP 200 JSON body as a UTF-8 file. Exclude HTTP headers, credentials and request traces. The file must fit in one page and be at most 8 MiB. If the response includes a previous or next cursor, use the online check to retrieve all pages. Do not delete cursors or change timestamps.
3. Transfer the file securely to a restricted local directory. Leave the host and token fields blank, enter the tenant and age, then select **Importa risposta JSON**. This operation makes no Acronis request. The file has no cryptographic proof of origin, so verify its source and integrity independently.

## Interpret the result

- The query `timestamp` must be less than 30 minutes old and cannot be in the future. Use ISO 8601 timestamps with an explicit UTC offset or `Z`. File modification time is ignored.
- Exactly one `resource.machine` must match the tenant and host. A short host name matches the first DNS label. Duplicate matches require review.
- Both `aggregate.status` and `aggregate.running.state` must be `idle`. Each `policy.backup.machine` must have a recent success and no later unconfirmed attempt. At least one such policy is required.
- The parser follows the [v4 OpenAPI schema](https://developer.acronis.com/doc/resource-policy-management/v4/reference/openapi.json) for `ResourceStatusPageList` and `PolicyExecutions`. Older guide examples with `last_run` and `last_success_run`, or missing query time and activity fields, cannot establish a healthy result. Hypervisor guest resources and other policy types are outside this check.

### Synthetic example

This shortened example illustrates the fields the reader uses. Its fixed dates will fail freshness checks. Only use a new unmodified response for maintenance.

~~~json
{
  "timestamp": "2024-01-12T10:00:00Z",
  "paging": { "cursors": { "total": 1 } },
  "items": [
    {
      "context": {
        "tenant_id": "123456",
        "name": "LAB-NODE.example.invalid",
        "type": "resource.machine"
      },
      "aggregate": { "status": "idle", "running": { "state": "idle" } },
      "policies": [
        {
          "type": "policy.backup.machine",
          "last_run_time": "2024-01-12T08:00:00Z",
          "last_success_run_time": "2024-01-12T08:15:00Z"
        }
      ]
    }
  ]
}
~~~

## Protect the data

Online checks request the selected tenant's machines and match names locally. The adapter clears the token field and does not save the bearer token or raw response. A session that includes the check retains the host, tenant, timestamps, health result and summary in local state and the full JSON report. The reduced diagnostic ZIP excludes those backup details. Protect full reports and any exported response, which may list other machines. Remove the source file according to your organization's retention policy.

Automated tests exercise [synthetic responses](../tests/BackupTests.cs) and simulated HTTP transport. A live tenant check remains part of [Windows lab verification](windows-lab.md).
