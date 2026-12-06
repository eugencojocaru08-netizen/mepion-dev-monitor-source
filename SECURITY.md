# Security

For a security issue, use **Security → Report a vulnerability** on GitHub when the repository offers that option. Otherwise request a private reporting channel from the maintainer without sharing sensitive details in the request.

In the private report, include the affected version, Windows and Git versions, the expected protection and the observed result. Use synthetic data. A real token, customer repository, cache, screenshot or crash log is unnecessary. If a credential was exposed, revoke it with the issuer, replace it, and review its access history.

DevMonitor uses the current user's filesystem access and GitHub CLI identity. Prefer a credential restricted to the selected repositories and read operations for metadata, issues, pull requests, check runs, statuses and repository contents where needed. Keep the executable directory, PATH, configuration and local repositories under trusted control. A clone's local configuration and a writable shared directory are security boundaries. Snapshots are plain JSON in the user's profile. Manage their retention according to the sensitivity of the monitored repositories.

When reporting an issue with a local build, include its source commit.
