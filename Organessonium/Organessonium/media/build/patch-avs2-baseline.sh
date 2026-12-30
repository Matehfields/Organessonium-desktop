#!/usr/bin/env bash
# Apply the x86-64-v2 policy to the pinned DAVS2/XAVS2 Makefiles before configuring.
# Keep the ISA-specific OBJAVX rule unchanged; runtime CPUID dispatch selects it.
set -euo pipefail
[[ $# == 1 ]] || { echo 'Usage: patch-avs2-baseline.sh <sources-directory>' >&2; exit 2; }
for codec in davs2 xavs2; do
    makefile="$1/$codec/build/linux/Makefile"
    [[ -f "$makefile" ]] || { echo "Missing AVS2 source: $codec" >&2; exit 1; }
    # The pinned upstream declares one standalone SIMD flag list. Fail on a
    # changed layout rather than silently marking an unpatched source as safe.
    [[ $(grep -Ec '^CFLAGS[[:space:]]*\+=[[:space:]]+-mmmx([[:space:]]|$)' "$makefile") == 1 ]] ||
        { echo "Unexpected SIMD flags in $codec" >&2; exit 1; }
    grep -A 3 -F '$(OBJAVX):' "$makefile" | grep -q -- '-mavx2' ||
        { echo "Missing isolated AVX2 build rule in $codec" >&2; exit 1; }
    # Match tokens individually (including adjacent flags). Never strip the
    # ISA flags of specialized object recipes or edit unrelated Makefile lines.
    sed -i -E ':again; /^CFLAGS[[:space:]]*\+=/ { s/[[:blank:]]+-m(avx[[:alnum:]]*|sse4a)([[:blank:]]|$)/\2/g; t again; }' "$makefile"
    if grep -E '^CFLAGS[[:space:]]*\+=' "$makefile" | grep -Eq -- '(^|[[:space:]])-m(avx[[:alnum:]]*|sse4a)([[:space:]]|$)'; then
        echo "Unsupported global ISA flags remain in $codec" >&2
        exit 1
    fi
    # The public x64 ABI guarantees only 16-byte stack alignment, even when
    # the codec internally uses 32-byte AVX2 objects. Upstream's configure
    # prefers 32 globally; an FFmpeg caller can then enter with a misaligned
    # stack and vmovdqa faults. Keep 16 as the ABI boundary; the compiler
    # and assembly realign individual SIMD locals as necessary.
    configure="$1/$codec/build/linux/configure"
    if ! grep -Fq 'if [ "$ARCH" = X86_64 ]; then # Organessonium AVS2 ABI' "$configure"; then
        [[ $(grep -Fc "if cc_check '' -mpreferred-stack-boundary=5 ; then" "$configure") == 1 ]] ||
            { echo "Unexpected stack alignment configuration in $codec" >&2; exit 1; }
        sed -i -e "/if cc_check '' -mpreferred-stack-boundary=5 ; then/c\\
    if [ \"\$ARCH\" = X86_64 ]; then # Organessonium AVS2 ABI\\
        CFLAGS=\"\$CFLAGS -mpreferred-stack-boundary=4 -mincoming-stack-boundary=4\"\\
        stack_alignment=16\\
    elif cc_check '' -mpreferred-stack-boundary=5 ; then" "$configure"
    fi
    grep -Fq 'if [ "$ARCH" = X86_64 ]; then # Organessonium AVS2 ABI' "$configure" ||
        { echo "Could not apply x64 stack ABI to $codec" >&2; exit 1; }
    echo "AVS2 baseline and x64 ABI verified: $codec"
done
