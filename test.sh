#!/bin/bash
# Runs all tests. Usage: ./test.sh [folder for window pictures] [name filter]
cd "$(dirname "${BASH_SOURCE[0]}")" && source ./env.sh
TESSERA_SHOTS="$1" dotnet test tests/Tessera.Tests ${2:+--filter "$2"}
