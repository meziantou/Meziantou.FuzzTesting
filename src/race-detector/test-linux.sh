#!/bin/sh
# Builds the race detector for Linux and tests it in containers: test-linux.sh <glibc|musl> <output directory>
# The tests must be built before: dotnet build --configuration Release tests/Meziantou.FuzzTesting.RaceDetector.Tests
set -eu
libc=$1
mkdir -p "$2"
output=$(cd "$2" && pwd)
crate=$(cd "$(dirname "$0")" && pwd)
tests=$crate/../../tests/Meziantou.FuzzTesting.RaceDetector.Tests/bin/Release

docker build --build-arg "LIBC=$libc" --target library --output "$output" "$crate"

test_in() {
    echo "--- Tests of $2 in run-$libc-$1"
    image=meziantou-race-detector-run-$libc-$1
    docker build --quiet --target "run-$libc-$1" --tag "$image" "$crate"
    docker run --rm --volume "$output:/library:ro" --volume "$tests/$2:/tests:ro" --workdir /tmp \
        --env CI=true --env "MEZIANTOU_RACE_RELEASE_TESTS=${MEZIANTOU_RACE_RELEASE_TESTS:-0}" --env DOTNET_CLI_TELEMETRY_OPTOUT=true --env MEZIANTOU_RACE_TEST_LIBRARY=/library/libmeziantou_race_detector.so \
        "$image" dotnet /tests/Meziantou.FuzzTesting.RaceDetector.Tests.dll --results-directory /tmp/results
}

test_in net10.0 net10.0
test_in net11.0 net11.0
if [ "$libc" = musl ]; then
    test_in oldest net10.0
else
    test_in oldest net11.0
fi
