# Running Finance

At the first start the setup asks for the setup code from the log, then creates the first account (password, authenticator app, recovery codes). There is nothing to configure in files: the settings live in the app.

For anything but this machine, put a reverse proxy with HTTPS in front and set its address in the app (Settings, Installation, trusted proxies).

**Backup:** everything worth keeping is in two volumes, `db` (the database) and `data` (the server's key file). Back up both.
