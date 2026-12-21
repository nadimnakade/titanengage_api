#!/bin/sh
set -eu
exec dotnet /app/TitanEngage.Ocr.Api.dll --urls "http://0.0.0.0:${PORT:-10000}"
