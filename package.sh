#!/bin/bash
# Builds everything that people install into dist/. Usage: ./package.sh [mac|windows|linux|android|server ...]
cd "$(dirname "${BASH_SOURCE[0]}")" && source ./env.sh
exec python3 packaging/package.py "$@"
