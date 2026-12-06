#ifndef CORION_ADBLOCK_H
#define CORION_ADBLOCK_H

#ifdef __cplusplus
extern "C" {
#endif

#if defined(_WIN32)
#define CORION_ADBLOCK_API __declspec(dllimport)
#define CORION_ADBLOCK_CALL __cdecl
#else
#define CORION_ADBLOCK_API
#define CORION_ADBLOCK_CALL
#endif

/* All inputs are NUL-terminated UTF-8, borrowed only during the call. The handle
 * owns one immutable filter generation. Serialize destruction with outstanding
 * calls. Null handles/inputs fail open; every function contains Rust panics.
 * Configuration: {lists:[{text:string,permissionMask:integer}],resources:array}
 * resources use the published adblock 0.13.3 Resource serde JSON representation:
 * {name,aliases,kind:{mime:"application/javascript"},content:base64,
 *  dependencies:[canonical names],permission:integer}. kind may also be
 * "template". Permission masks are unsigned integers from 0 through 255.
 * create returns null on invalid configuration/resources or panic. */
typedef void* CorionAdblockHandle;
CORION_ADBLOCK_API CorionAdblockHandle CORION_ADBLOCK_CALL
corion_adblock_create(const char* json);

/* Input: {url:string,sourceUrl:string,requestType:string,method?:string}.
 * Output: {matched:bool,redirect:string|null,rewrittenUrl:string|null,
 *          exception:bool,error:string|null}.
 * matched means the request should be blocked after considering exceptions.
 * Redirects are upstream data URLs, and apply only when matched is true.
 * rewrittenUrl applies when matched is false. A null result fails open. */
CORION_ADBLOCK_API char* CORION_ADBLOCK_CALL
corion_adblock_check(CorionAdblockHandle handle, const char* json);

/* Output: {hideSelectors:string[],exceptions:string[],generichide:bool,
 *          injectedScript:string,proceduralActions:object[]}.
 * exceptions go directly to selectors. Do not query generic selectors when
 * generichide is true. injectedScript is upstream-generated scriptlet code.
 * proceduralActions contain decoded upstream procedural/action filter JSON. */
CORION_ADBLOCK_API char* CORION_ADBLOCK_CALL
corion_adblock_cosmetics(CorionAdblockHandle handle, const char* url);

/* Input: {classes:string[],ids:string[],exceptions:string[]}. Output: string[]
 * containing selectors which need display:none!important on observed elements.
 * Class/id names have no leading '.' or '#'. A null result fails open. */
CORION_ADBLOCK_API char* CORION_ADBLOCK_CALL
corion_adblock_selectors(CorionAdblockHandle handle, const char* json);

CORION_ADBLOCK_API void CORION_ADBLOCK_CALL
corion_adblock_destroy(CorionAdblockHandle handle);

/* Free each non-null result from check/cosmetics/selectors exactly once. */
CORION_ADBLOCK_API void CORION_ADBLOCK_CALL
corion_adblock_free_string(char* string);

#ifdef __cplusplus
}
#endif

#endif
