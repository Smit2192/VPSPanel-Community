# Project configuration import

Projects ? Import configuration accepts the version 1 JSON produced by the existing project-level or all-project Export configuration action. Limit: 1 MB and 1?50 projects, with 1?2 components per project.

Upload ? validate/preview ? confirm. The preview is authenticated with ASP.NET Data Protection, bound to the administrator and expires in 15 minutes. Confirmation revalidates data and current database conflicts, then saves all projects in one serializable transaction. A conflict aborts the whole import. Existing records are never updated or overwritten.

Imported fields include project/component settings, deployment settings and configured domains. IDs are regenerated. Fresh FTP credentials are generated and encrypted by the destination panel vault. Environment secrets, existing FTP passwords, SSL certificates, deployment history and DNS verification state are not imported. Add environment variables separately. Configurations with conflicts can be edited as JSON before uploading again.

Server provisioning is optional and off by default. Selecting the checkbox queues jobs after the database transaction commits. Without it, configuration is saved for later setup from the project. Provisioning requires the existing Linux helper and enabled worker.

## HTTP contract

All routes require Administrators. POSTs require antiforgery tokens; responses are no-store.

- GET `/Projects/ImportConfiguration`: upload form.
- POST `/Projects/ImportConfiguration/Preview`: multipart `configuration` file; returns preview and protected token or validation errors.
- POST `/Projects/ImportConfiguration/Confirm`: `previewToken`, optional `provision=true`; imports atomically and redirects to projects. Invalid/expired tokens and conflicting input return errors without saving projects.

No schema migration is required. Validation covers required fields, supported enums, model length limits, existing project validation, domain/name/key/port conflicts within the upload and destination, and deployment host/path/limit checks. The JSON export contains no environment secrets; do not add secrets to configuration files.
