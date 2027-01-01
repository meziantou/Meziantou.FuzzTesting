# Builds the race detector for Linux, and runs .NET where it must load. test-linux.sh uses it, on CI and on a development machine.
#   docker build --build-arg LIBC=musl --target library --output <directory> src/race-detector
#
# The version of Rust must be the one of rust-toolchain.toml.
ARG LIBC=glibc

# The oldest distribution supported by .NET 11 has the glibc of RHEL 8 (2.28): a library linked on a newer one may not load there
FROM rust:1.100.1 AS rust
FROM almalinux:8 AS build-glibc
RUN dnf install --assumeyes --quiet gcc
COPY --from=rust /usr/local/rustup /usr/local/rustup
COPY --from=rust /usr/local/cargo /usr/local/cargo
ENV RUSTUP_HOME=/usr/local/rustup CARGO_HOME=/usr/local/cargo PATH=/usr/local/cargo/bin:/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin

# The oldest Alpine supported by .NET 10
FROM rust:1.100.1-alpine3.21 AS build-musl

FROM build-${LIBC} AS build
ARG LIBC
WORKDIR /race-detector
COPY . .
RUN cargo fmt --check
RUN cargo clippy --all-targets --locked
RUN cargo test --locked
RUN cargo build --release --locked
RUN sh check-symbols.sh "$LIBC" target/release/libmeziantou_race_detector.so

FROM scratch AS library
COPY --from=build /race-detector/target/release/libmeziantou_race_detector.so /

# Where .NET runs: the official images, without installing anything, and the oldest distributions
FROM mcr.microsoft.com/dotnet/runtime:10.0-alpine AS run-musl-net10.0
FROM mcr.microsoft.com/dotnet/runtime:11.0-alpine AS run-musl-net11.0
FROM rust:1.100.1-alpine3.21 AS run-musl-oldest
COPY --from=run-musl-net10.0 /usr/share/dotnet /usr/share/dotnet
ENV PATH=/usr/share/dotnet:/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS run-glibc-net10.0
FROM mcr.microsoft.com/dotnet/runtime:11.0 AS run-glibc-net11.0
FROM almalinux:8 AS run-glibc-oldest
COPY --from=run-glibc-net11.0 /usr/share/dotnet /usr/share/dotnet
ENV PATH=/usr/share/dotnet:/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1
