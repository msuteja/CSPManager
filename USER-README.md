# Normal user request guide

Every managed site subfolder has its own:

```text
user_csp_request
```

Put the completed JSON directly in the `user_csp_request` folder belonging to
the exact subfolder you want to change. Do not create or use an `incoming`
subfolder. The configured folder identifies both the site and target, so new
requests need neither `site` nor `target`.

```json
{
  "author": "optional-name",
  "actions": {
    "add": {
      "directives": [
        {
          "directive": "script-src",
          "urls": ["https://cdn.example.com"]
        }
      ]
    },
    "edit": {
      "directives": [
        {
          "directive": "img-src",
          "urlReplacements": [
            {
              "oldUrl": "https://old.example.com",
              "newUrl": "https://new.example.com"
            }
          ]
        }
      ]
    },
    "delete": {
      "directives": [
        {
          "directive": "connect-src",
          "urls": ["https://remove.example.com"]
        }
      ]
    }
  }
}
```

Normal users may add, edit, and delete URL sources. Keyword changes and complete
directive creation/deletion require IT-admin access.

Public URL sources are not pinged. The service validates their syntax, then
checks only the target sub-site through its configured localhost port and path.

Results:

- `Success`: every requested item succeeded;
- `Partial Success`: at least one item succeeded and at least one failed;
- `Failure`: no item succeeded, or the post-change check failed and the backup
  was restored.

The request and `.result.json` appear in that target's `processed` or `failed`
folder. Detailed results also appear only on the owning site's dashboard.

The service writes the CSP change first and then checks the configured localhost
site path. It does not send a pre-change health request. A configured healthy
response—such as 200 or 404—keeps the change; an unaccepted response causes
automatic rollback.
