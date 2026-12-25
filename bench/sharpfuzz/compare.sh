#!/bin/bash
# Runs SharpFuzz (libfuzzer-dotnet) and dotnet fuzz on the planted bugs of bench/benchmark.json, in this container.
# Not on the coverage targets: their parsers are in the shared framework, not in the output folder that SharpFuzz instruments.
# Usage: compare.sh <seeds> <parallel>; results in /work/results/<fuzzer>/<target>/<seed>
SEEDS=${1:-3}; PARALLEL=${2:-5}
CLI=/work/cli/dotnet-fuzz.dll
TARGETS=/work/targets/FuzzBench.Targets.dll
if [ ! -f /work/out/Harness.dll ]; then
  # The harness, with the targets instrumented by SharpFuzz
  dotnet publish /work/Harness -c Release -o /work/out || exit 1
  sharpfuzz /work/out/FuzzBench.Targets.dll || exit 1
fi
jobs() {
  for t in Version KeywordSequence TransactionStateMachine Ini JsonProperty Checksum AffineBytes CoupledEquations KeyValueEquations ParsedEquations; do
    for s in $(seq 1 $SEEDS); do for f in sharpfuzz dotnetfuzz; do echo "$f PlantedBugs.$t $s 2000000"; done; done
  done
}
run() {
  f=$1; t=$2; s=$3; n=$4; d=/work/results/$f/$t/$s
  rm -rf $d; mkdir -p $d/corpus $d/crashes
  start=$(date +%s%N)
  if [ $f = sharpfuzz ]; then
    seeds=""; [ -d /work/seeds/$t ] && seeds=/work/seeds/$t
    timeout 20m libfuzzer-dotnet --target_path=/work/out/Harness --target_arg=$t -runs=$n -seed=$s -print_final_stats=1 \
      -artifact_prefix=$d/crashes/ $d/corpus $seeds > $d/fuzz.log 2>&1
    code=$?
  else
    timeout 20m dotnet $CLI run --assembly $TARGETS -t $t -o $d --runs $n --seed $s --max-time 20m > $d/fuzz.log 2>&1
    code=$?
    rm -rf $d/.instrumented $d/.work*
  fi
  echo "exit=$code ms=$(( ($(date +%s%N) - start) / 1000000 ))" > $d/run.txt
  echo "$f $t $s: $(tr '\n' ' ' < $d/run.txt)"
}
export -f run; export CLI TARGETS
jobs | xargs -P $PARALLEL -L 1 bash -c 'run "$@"' _
