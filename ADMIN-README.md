# IT administrator request guide

Submit privileged requests through the exact target's configured protected
`AdminIncomingDirectory`, which defaults to:

```text
user_csp_request\admin-incoming
```

The folder identifies the site and target. New requests need neither property.

Administrators may use normal URL operations plus:

- `keywords` for keyword additions/deletions;
- `keywordReplacements` for keyword edits;
- `createDirective: true`; and
- `deleteDirective: true`.

```json
{
  "author": "it-admin",
  "actions": {
    "add": {
      "directives": [
        {
          "directive": "worker-src",
          "createDirective": true,
          "keywords": ["self", "unsafe-inline"],
          "urls": ["https://workers.example.com"]
        }
      ]
    },
    "delete": {
      "directives": [
        {
          "directive": "object-src",
          "deleteDirective": true
        }
      ]
    }
  }
}
```

Every target stores snapshots here:

```text
<target-subfolder>\webconfig-backups
```

Both `admin-incoming` and `webconfig-backups` are restricted to LocalSystem and
local Administrators by:

```powershell
.\secure-service-folders.ps1 -PublishDirectory C:\CSPManager
```

Run the script after installation and whenever a site or target is added
through hot reload. The installer also configures both folder names as IIS
hidden segments.
