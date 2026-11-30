# Agent Notes — xRepoNotes

## Pending Security Fixes
- **Remove or harden `Services/SyncServer.cs`**: `SyncServer.cs` is currently unused, but binds `http://+:{port}/` with `Access-Control-Allow-Origin: *` and no auth. Delete it if obsolete, or restrict it to `127.0.0.1`, remove wildcard CORS, and require bearer token authentication.
