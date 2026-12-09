# Provider model discovery in Admin mode

The provider registry shows a discovery action only when the server reports explicit metadata enrollment and the current session has both provider-read and model-discovery grants. Discovery requires a user action. It returns up to 64 visible model identifiers and names from the registered metadata adapter. An indicator reports additional provider results beyond the bounded page. The portal discards a previous response on a rejected or superseded request.

The scope, provider identifier and grant declaration revisions are rechecked. Tokens, account details, hidden models and provider credentials stay outside the response. Listing public model metadata and executing a model have separate grants. The headless command is `platform models PROVIDER`. The native directory journey exercises the stock offline rehearsal model and checks that the number of execution attempts stays unchanged.
