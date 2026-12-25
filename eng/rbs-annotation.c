// What Boule calls in librbs. The library's own functions take and return structs, which are awkward to reach from .NET.

#include <stdint.h>
#include <stdlib.h>
#include <string.h>

#include "rbs/parser.h"
#include "rbs/serialize.h"
#include "rbs/util/rbs_encoding.h"

static void copy_out(const char *bytes, size_t length, char **out, int32_t *out_length) {
    *out = malloc(length == 0 ? 1 : length);
    memcpy(*out, bytes, length);
    *out_length = (int32_t) length;
}

// Parses one annotation in UTF-8, without its leading '#'. Returns 1 and the serialized node, 0 if there is none, or -1 and
// a message, with the character it is about in `position`. `out` is to be freed with boule_rbs_free.
int32_t boule_rbs_annotation(const char *source, int32_t length, int32_t trailing, char **out, int32_t *out_length, int32_t *position) {
    *out = NULL;
    *out_length = 0;
    *position = 0;
    rbs_parser_t *parser = rbs_parser_new(rbs_string_new(source, source + length), RBS_ENCODING_UTF_8_ENTRY, 0, length);
    if (parser == NULL) return 0;

    rbs_ast_ruby_annotations_t *annotation = NULL;
    bool ok = trailing ? rbs_parse_inline_trailing_annotation(parser, &annotation) : rbs_parse_inline_leading_annotation(parser, &annotation);
    int32_t status = 0;
    if (parser->error != NULL) {
        copy_out(parser->error->message, strlen(parser->error->message), out, out_length);
        *position = parser->error->token.range.start.char_pos;
        status = -1;
    } else if (ok && annotation != NULL) {
        rbs_string_t bytes = rbs_serialize_node(parser->allocator, &parser->constant_pool, (rbs_node_t *) annotation);
        copy_out(bytes.start, rbs_string_len(bytes), out, out_length);
        status = 1;
    }
    rbs_parser_free(parser);
    return status;
}

void boule_rbs_free(char *out) {
    free(out);
}
