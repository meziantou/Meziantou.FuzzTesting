FROM mcr.microsoft.com/dotnet/sdk:10.0
RUN apt-get update && apt-get install -y --no-install-recommends clang libclang-rt-18-dev git && rm -rf /var/lib/apt/lists/*
RUN git clone --depth 1 https://github.com/Metalnem/libfuzzer-dotnet /opt/libfuzzer-dotnet \
 && clang -fsanitize=fuzzer /opt/libfuzzer-dotnet/libfuzzer-dotnet.cc -o /usr/local/bin/libfuzzer-dotnet
RUN dotnet tool install --global SharpFuzz.CommandLine
ENV PATH="${PATH}:/root/.dotnet/tools"
WORKDIR /work
