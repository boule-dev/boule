/* How C++ and the errors of Ruby get along. Only for extensions that are machine code: Rilica has no exceptions of C++. Used by run.py */
#include <ruby.h>
#include <functional>
#include <ruby/thread.h>
#include <string>
#include <vector>
#include <map>
#include <memory>
#include <stdexcept>
#include <thread>
#include <regex>
static int alive = 0;
struct Guard { Guard() { alive++; } ~Guard() { alive--; } };
struct Global { std::map<std::string,int> m; Global() { m["ready"] = 42; } } global;
struct RubyError_ { int state; };
static VALUE call_yield(VALUE v) { return rb_yield(v); }
/* the way of Rice and rb-sys: a Ruby error becomes one of C++ and back */
static VALUE protect(VALUE v) { int s; VALUE r = rb_protect(call_yield, v, &s); if (s) throw RubyError_{s}; return r; }
static VALUE global_(VALUE) { return INT2FIX(global.m["ready"]); }
static VALUE alive_(VALUE) { return INT2FIX(alive); }
static VALUE inside(VALUE, VALUE n) {
  try { Guard g; std::vector<int> v(3); return INT2FIX(v.at(NUM2INT(n))); }
  catch (const std::out_of_range &e) { return rb_str_new_cstr("out_of_range"); }
}
static VALUE convert(VALUE self, VALUE v) {
  int state = 0; VALUE r = Qnil; std::string message;
  try { Guard g; r = protect(v); }
  catch (const RubyError_ &e) { state = e.state; }
  catch (const std::exception &e) { message = e.what(); }
  if (state) rb_jump_tag(state);
  return r;
}
static VALUE to_ruby(VALUE, VALUE s) {
  char text[200] = "";
  try { Guard g; std::stoi(std::string(RSTRING_PTR(s), RSTRING_LEN(s))); }
  catch (const std::exception &e) { snprintf(text, sizeof text, "%s", e.what()); }
  if (*text) rb_raise(rb_eArgError, "C++: %s", text);
  return Qtrue;
}
static VALUE skipped(VALUE, VALUE v) { Guard g; try { rb_yield(v); } catch (...) { return rb_str_new_cstr("caught"); } return Qnil; }
static VALUE nested(VALUE, VALUE n) { /* C++ throws across C frames, not across Ruby */
  try { std::function<int(int)> f = [&](int i) -> int { Guard g; if (!i) throw std::runtime_error("deep"); return f(i - 1); }; f(NUM2INT(n)); }
  catch (const std::runtime_error &e) { return rb_str_new_cstr(e.what()); }
  return Qnil;
}
static void *work(void *p) { try { std::thread t([&] { *(long *)p = 7; }); t.join(); throw 1; } catch (int i) { *(long *)p += i; } return p; }
static VALUE nogvl(VALUE) { long n; rb_thread_call_without_gvl(work, &n, 0, 0); return LONG2NUM(n); }
static VALUE regex(VALUE, VALUE s) { std::smatch m; std::string t(StringValueCStr(s)); return std::regex_search(t, m, std::regex("(\\w+)@(\\w+)")) ? rb_str_new_cstr(m[2].str().c_str()) : Qnil; }
struct Box { std::vector<std::string> v; Guard g; };
static void box_free(void *p) { delete (Box *)p; }
static const rb_data_type_t box_type = {"Box", {0, box_free}};
static VALUE box_new(VALUE k) { return TypedData_Wrap_Struct(k, &box_type, new Box); }
static VALUE box_add(VALUE o, VALUE s) { Box *b; TypedData_Get_Struct(o, Box, &box_type, b); b->v.emplace_back(StringValueCStr(s)); return SIZET2NUM(b->v.size()); }
#define M(n, a) rb_define_singleton_method(m, #n, RUBY_METHOD_FUNC(n), a)
extern "C" void Init_cxx_test(void) {
  VALUE m = rb_define_module("Cx");
  rb_define_singleton_method(m, "global", RUBY_METHOD_FUNC(global_), 0); rb_define_singleton_method(m, "alive", RUBY_METHOD_FUNC(alive_), 0);
  M(inside, 1); M(convert, 1); M(to_ruby, 1); M(skipped, 1); M(nested, 1); M(nogvl, 0); M(regex, 1);
  VALUE b = rb_define_class_under(m, "Box", rb_cObject); rb_define_alloc_func(b, box_new); rb_define_method(b, "add", RUBY_METHOD_FUNC(box_add), 1);
}
