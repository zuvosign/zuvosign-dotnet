# Security

Please tell us about a security problem in this package or in the ZuvoSign API privately, by email to
hello@zuvosign.com, with "Security" in the subject. Do not open a public issue for it.

Tell us what you found, how to reproduce it, and which version you used. We answer within a few working days and tell
you when it is fixed. Please give us a fair time to fix it before you speak about it in public.

What this package does to keep your key safe:

- The key is sent only over https (plain http is allowed only for localhost, 127.0.0.1 and [::1]).
- The key is never part of `ToString()`, an exception message or `LastResponse`.
- Redirects are not followed (the library's own handler and the one `AddZuvoSign` sets up), so the key never goes to
  another host.
- Path values are escaped, so an id can never reach another route.
- A downloaded file's name is only the last part of the name the API gave, so `SaveToAsync` never writes outside the
  folder you chose, and it does not replace a file unless you ask.
- Webhook signatures are compared in constant time, and old signatures are refused.
- The package has no dependencies on .NET 10 and 11; on .NET Standard 2.0 it uses Microsoft's System.Text.Json and
  Microsoft.Bcl.AsyncInterfaces only.
