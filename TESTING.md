# Test suite

Run the dependency-free test runner:

```powershell
.\run-tests.ps1
```

Or:

```powershell
dotnet run `
  --project .\tests\CspWebConfigService.Tests\CspWebConfigService.Tests.csproj `
  -c Release
```

The suite covers:

- URL and keyword add/edit/delete;
- partial success and duplicate behavior;
- directive permissions;
- source equivalence and syntax rules;
- request target inference;
- nested sites and targets;
- post-write-only localhost health checks and rollback;
- configurable user, admin, processed, and failed directories;
- explicitly accepted non-5xx health responses such as 404;
- per-target `webconfig-backups`;
- hot-added site request, backup, and dashboard folders;
- site-isolated logs and CSP inventory;
- settings reload fallback;
- dated text logs with multi-line request blocks and a 120-character physical
  line limit; and
- source-specific dashboard request IDs and latest-update dates.

The automated suite uses an in-memory HTTP handler. It requires neither
internet access nor a live IIS server.

For final IIS testing:

1. Configure every site's correct localhost port in `BaseUrl`.
2. Confirm each target `HealthCheckPath` returns an accepted status.
3. Run the service with `--console`.
4. Confirm every target receives `user_csp_request`, its configured processing
   directories, and `webconfig-backups`.
5. Confirm every site receives its own dashboard files.
6. Submit one request per site.
7. Confirm each request appears only on its owning site dashboard.
8. Submit an effective change and confirm the localhost endpoint is requested
   only after `web.config` is written.
9. Simulate an unaccepted endpoint response and confirm automatic rollback.
10. Read the daily text log and confirm the request has sequential steps from
    `REQUEST DETECTED` through `COMPLETE`.
