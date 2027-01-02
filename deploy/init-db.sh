#!/bin/sh
# Runs once, when the database volume is new. The app gets its own role, which is not an administrator.
set -eu
psql -v ON_ERROR_STOP=1 -U postgres -v password="$APP_PASSWORD" -v name="$APP_DATABASE" <<'SQL'
CREATE ROLE neststay_app LOGIN PASSWORD :'password';
CREATE DATABASE :"name" OWNER neststay_app;
REVOKE CONNECT ON DATABASE :"name" FROM PUBLIC;
SQL
