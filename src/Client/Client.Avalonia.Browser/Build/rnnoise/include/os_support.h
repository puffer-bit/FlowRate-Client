/* The generic path of vec.h (no SSE, AVX or NEON, as in WebAssembly) includes os_support.h of Opus, which the
   release tarball of RNNoise 0.2 lacks. It takes OPUS_CLEAR of it alone: zero n elements. Used by build.sh only. */
#ifndef FLOWRATE_OS_SUPPORT_H
#define FLOWRATE_OS_SUPPORT_H
#include <string.h>
#define OPUS_CLEAR(dst, n) (memset((dst), 0, (n)*sizeof(*(dst))))
#endif
