#!/bin/sh
# Checks what the library needs from the system: check-symbols.sh <glibc|musl> <library>
set -eu
libc=$1
library=$2

needed=$(readelf --dynamic --wide "$library" | sed -n 's/.*(NEEDED).*\[\(.*\)\]/\1/p')
echo "Needs: $(echo "$needed" | tr '\n' ' ')"
for name in $needed; do
    case "$libc:$name" in
        # These are in the official images of .NET, which needs them too
        *:libgcc_s.so.1) ;;
        musl:libc.musl-*.so.1 | musl:libc.so) ;;
        glibc:libc.so.6 | glibc:libm.so.6 | glibc:libdl.so.2 | glibc:libpthread.so.0 | glibc:librt.so.1 | glibc:ld-linux-*.so.*) ;;
        *)
            echo "error: unexpected dependency: $name" >&2
            exit 1
            ;;
    esac
done

if [ "$libc" = musl ]; then
    # With a second copy of the C library in the process, the library would not need the one of the system (T4)
    echo "$needed" | grep -q '^libc\.' || {
        echo "error: the C library is linked statically" >&2
        exit 1
    }
else
    newest=$(readelf --version-info --wide "$library" | grep -o 'GLIBC_[0-9.]*' | sort -u -V | tail -n 1)
    echo "Newest version of glibc needed: $newest"
    [ "$(printf '%s\nGLIBC_2.28\n' "$newest" | sort -V | tail -n 1)" = GLIBC_2.28 ] || {
        echo "error: glibc 2.28 is the oldest version supported" >&2
        exit 1
    }
fi
