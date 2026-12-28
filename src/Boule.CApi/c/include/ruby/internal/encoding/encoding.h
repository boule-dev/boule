/* Boule: CRuby's own header, but the number of the encoding is not in struct RBasic, so what writes it there tells Boule instead. */
#ifndef BOULE_ENCODING_H
#define BOULE_ENCODING_H
#include_next <ruby/internal/encoding/encoding.h>
#undef RB_ENCODING_SET_INLINED
#undef ENCODING_SET_INLINED
#define RB_ENCODING_SET_INLINED rb_enc_set_index
#define ENCODING_SET_INLINED rb_enc_set_index
#endif
