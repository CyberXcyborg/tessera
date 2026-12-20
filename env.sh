# Source this to use the .NET SDK that lives inside this folder.
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]:-${(%):-%x}}")" && pwd)"
export DOTNET_ROOT="$ROOT/.tools/dotnet" DOTNET_CLI_HOME="$ROOT/.tools/home" NUGET_PACKAGES="$ROOT/.tools/nuget"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 AVALONIA_TELEMETRY_OPTOUT=1
export PATH="$DOTNET_ROOT:$PATH"
# The first time, the SDK is downloaded from Microsoft into .tools.
if [ ! -x "$DOTNET_ROOT/dotnet" ]; then
  mkdir -p "$ROOT/.tools" && curl -fsSL https://dot.net/v1/dotnet-install.sh -o "$ROOT/.tools/dotnet-install.sh" && bash "$ROOT/.tools/dotnet-install.sh" --channel 10.0 --install-dir "$DOTNET_ROOT" --no-path
fi
# Only for the Android app: Google's SDK, and the Java that comes with Android Studio.
[ -d "${ANDROID_HOME:=$HOME/Library/Android/sdk}" ] && export ANDROID_HOME
[ -d "${JAVA_HOME:=/Applications/Android Studio.app/Contents/jbr/Contents/Home}" ] && export JAVA_HOME
