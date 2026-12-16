# Turns web/index.html into src/webpage.h (run this after changing the page).
import pathlib
html = pathlib.Path(__file__).with_name('index.html').read_text(encoding='utf-8')
assert ')WEBPAGE"' not in html
# split into chunks (some compilers limit one string literal)
parts = [html[i:i+12000] for i in range(0, len(html), 12000)]
out = '// Generated from web/index.html by web/make_header.py - do not edit by hand.\n#pragma once\nstatic const char *const kWebPage[] = {\n'
out += ',\n'.join('R"WEBPAGE(' + p + ')WEBPAGE"' for p in parts) + ',\nnullptr };\n'
pathlib.Path(__file__).parent.parent.joinpath('src', 'webpage.h').write_text(out, encoding='utf-8')
print(len(html), 'bytes,', len(parts), 'parts')
