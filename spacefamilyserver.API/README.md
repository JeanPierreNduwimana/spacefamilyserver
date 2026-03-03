# SpaceFamilyServer - OpenAI Flyer Parsing Fix Pack

## Why you were seeing 400/404
- 404 was caused by incorrect BaseAddress + relative path composition when BaseUrl did not end with "/".
- 400 was caused by using `response_format` with the Responses API, and/or using a model that does not support `json_schema`.

Docs:
- POST /v1/responses: https://developers.openai.com/api/reference/resources/responses/methods/create/
- Structured Outputs (Responses API uses `text.format`): https://developers.openai.com/api/docs/guides/structured-outputs/

## Required config (User Secrets recommended)
OpenAI:ApiKey = "sk-..."
OpenAI:Model  = "gpt-4o-mini" (recommended for json_schema)

BaseUrl can be:
- https://api.openai.com/
- https://api.openai.com/v1
(the app will normalize it)
