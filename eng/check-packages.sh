#!/bin/sh
# Checks that the packages contain the race detector of all the platforms: check-packages.sh <directory of the packages>
# A package without one of them would work everywhere else, and nobody would notice.
set -eu
directory=$1
check() {
    package=$(find "$directory" -name "$1.[0-9]*.nupkg")
    if [ ! -f "$package" ]; then
        echo "The package $1 is not in $directory" >&2
        exit 1
    fi

    content=$(unzip -Z1 "$package")
    count=0
    for file in win-x64/meziantou_race_detector.dll win-arm64/meziantou_race_detector.dll \
        osx-x64/libmeziantou_race_detector.dylib osx-arm64/libmeziantou_race_detector.dylib \
        linux-x64/libmeziantou_race_detector.so linux-arm64/libmeziantou_race_detector.so \
        linux-musl-x64/libmeziantou_race_detector.so linux-musl-arm64/libmeziantou_race_detector.so; do
        if ! echo "$content" | grep -q "^$2race-detector/$file\$"; then
            echo "$package doesn't contain $2race-detector/$file" >&2
            exit 1
        fi
        count=$((count + 1))
    done
    echo "$(basename "$package"): $count libraries, $(wc -c < "$package") bytes"
}

check Meziantou.FuzzTesting.Engine ""
check Meziantou.FuzzTesting.Tool "tools/net10.0/any/"
check Meziantou.FuzzTesting.Tool "tools/net11.0/any/"
