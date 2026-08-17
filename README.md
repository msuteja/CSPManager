# CSP Manager

A dependency-free .NET 10 Windows Service that manages Content Security Policy
headers across multiple IIS sites and their subfolders.

The service uses only .NET runtime APIs and the included Win32 service host.
There are no NuGet package references, third-party libraries, databases, web
frameworks, CDNs, or public-internet health checks.

## Build, test, publish, and install

Build machine requirement: .NET 10 SDK.

```powershell
dotnet build .\CSPWebConfigService.csproj -c Release

dotnet publish .\CSPWebConfigService.csproj `
  -c Release `
  -r win-x64 `
  --self-contained true `
  -o C:\CSPManager

sc.exe create "CSPManager" binPath= "C:\CSPManager\CSPManager.exe" start= demand
```

Edit the published `appsettings.json`, then run the following commands to run as a Windows Service:

```powershell
sc.exe start "CSPManager"
```

## Configuration structure

Configuration follows the actual IIS hierarchy:

```text
Service
  Site
    Target/subfolder
```

Each site has:

- one localhost URL and port;
- one dashboard output directory; and
- one or more managed targets/subfolders.

Each target has:

- one `web.config`;
- one request directory;
- one health-check path relative to the site's localhost URL;
- accepted health response codes; and
- a fixed `webconfig-backups` directory beside its `web.config`.

## Per-target folders

For every managed target, the service creates:

```text
target-folder\
  web.config
  webconfig-backups\
  user_csp_request\
    request.json
    admin-incoming\
    processed\
    failed\
```

`SiteDirectory` is the managed subfolder root, for example
`C:\inetpub\wwwroot\target-folder`. It may be omitted when `web.config` sits
directly in that folder; in that case it defaults to the `web.config` parent.
The configured `WebConfigPath` must remain inside `SiteDirectory`.

Normal user JSON files are placed directly in `user_csp_request`; there is no
`incoming` subfolder. `IncomingDirectory`, `AdminIncomingDirectory`,
`ProcessedDirectory`, and `FailedDirectory` are all configurable. If omitted,
they default respectively to `SiteDirectory\user_csp_request`, then
`admin-incoming`, `processed`, and `failed` beneath it as shown above. For
safety, all four paths must remain inside that target's `SiteDirectory`, and
they must be different from each other.

`webconfig-backups` is intentionally not configurable. It is always placed
directly under the target's `SiteDirectory`, avoiding accidental backups for
one subfolder being stored under another.

## Per-site dashboards

Every configured site receives a complete dashboard in its own
`DashboardOutputDirectory`:

```text
csp-dashboard\
  index.html
  health.html
  logs.html
  policies.html
  health.json
  logs.json
  policies.json
  dashboard.css
  health.js
  logs.js
  policies.js
```

The physical dashboard directory must be within that IIS site's content tree
or configured as an IIS application/virtual directory.

Each site dashboard contains only:

- that site's service heartbeat and configured target count;
- requests processed for targets in that site; and
- CSP directives/sources from that site's target web.config files.

The CSP inventory includes `Latest request ID` and `Last updated` for every
tracked source. The date is the processing time of the latest successful,
non-rolled-back operation that introduced that exact source:

- add: the added source receives the request date;
- edit: the replacement/new source receives the request date;
- create directive: every source created with the directive receives the
  request date; and
- delete: the deleted source disappears from the inventory.

Failures, duplicate attempts, and rolled-back changes do not update the date.
Sources that already existed before this feature was installed, were edited
outside the service, or no longer have retained audit history display `—`.
This is intentional: the service does not invent dates from the shared
web.config file timestamp. Dashboard dates are displayed in the browser's local
time zone and can be sorted by clicking `Last updated`.

Central daily service logs and audit JSONL files remain under `LogDirectory`.
They are shared because there is one Windows Service process:

```text
C:\CSPManager\logs\service-YYYY-MM-DD.txt
C:\CSPManager\logs\csp-audit-YYYY-MM-DD.jsonl
```

Older audit entries without a `site` property are retained on a site dashboard
only when their target name belongs to exactly one configured site.

## Request routing

The request folder determines both the site and target. New JSON requests do
not need `site` or `target`.

```json
{
  "author": "optional-name",
  "actions": {
    "add": {
      "directives": [
        {
          "directive": "script-src",
          "urls": [
            "https://cdn.example.com",
            "*.quora.com"
          ]
        }
      ]
    },
    "edit": {
      "directives": [
        {
          "directive": "img-src",
          "urlReplacements": [
            {
              "oldUrl": "https://old-images.example.com",
              "newUrl": "https://images.example.com"
            }
          ]
        }
      ]
    },
    "delete": {
      "directives": [
        {
          "directive": "connect-src",
          "urls": ["https://old-api.example.com"]
        }
      ]
    }
  }
}
```

A legacy `target` property is accepted only if it matches the target that owns
the request folder. This prevents a file placed under one subfolder from
changing another.

Normal user requests go directly into the target's configured
`IncomingDirectory`—the `user_csp_request` root by default. IT-admin requests
go to the configured protected `AdminIncomingDirectory`.

## Validation, status, and rollback

Public CSP source URLs are never contacted. They receive local validation:

- the value must contain a dot;
- only one source may appear per array item;
- introduced host sources must have a valid HTTP/HTTPS/WS/WSS host form;
- query strings, fragments, user information, line breaks, and semicolons are
  rejected where applicable; and
- existing normalization and duplicate/equivalence rules remain active.

For an effective change, the service:

1. Validates the JSON and calculates item-level changes in memory.
2. Creates a rollback snapshot under that target's `webconfig-backups`.
3. Saves `web.config` atomically.
4. Validates the written XML and CSP.
5. Sends the only normal health request to the target's localhost URL.
6. Keeps the change when the response code is listed in `HealthyStatusCodes`.
7. Restores the immediate snapshot when file validation or the post-write site
   check fails.
8. Checks the restored target and logs the rollback result.

There is no pre-change site request. A no-op or fully rejected request does not
write `web.config`, so it does not require a site health request.

`HealthyStatusCodes` accepts explicitly configured values from 200 through 499.
For example, `[200, 404]` is useful when the chosen IIS route deliberately
returns 404 but still proves the site and application pipeline are responding.
HTTP 500–599 responses can never be configured as healthy.

Duplicate, missing, and other item-level failures retain the existing
`Partial Success` behavior when other items in the request succeed. If the
post-change site check fails, the actual changes are rolled back and the whole
request is `Failure`.

## Hot reload

The service checks `appsettings.json` every polling cycle. A valid update:

- adds/removes sites and targets from active processing;
- applies new localhost ports and health paths;
- creates new request, backup, and dashboard folders;
- updates dashboard output locations; and
- changes processing/timing settings without restarting.

An invalid update is logged once, and the last valid configuration remains
active.