---
title: Getting started
nav_order: 2
---

# Getting started

Add Avro Source Generator to your existing .NET project, include a schema, and use its generated model. Run the commands below from the directory containing your `.csproj`.

## 1. Check your tools

Use **.NET SDK 10.0.100 or later**. Visual Studio users should use **Visual Studio 2026 18.0 or later** with .NET 10 support.

```bash
dotnet --version
```

The SDK runs the generator during compilation. The SDK requirement is separate from your application's target framework; the examples here use .NET 10. Keep generated language features and runtime dependencies compatible with your application's target.

## 2. Install the packages

This example uses Apache.Avro:

```bash
dotnet add package AvroSourceGenerator --version {{ site.docs_version.package_version }}
dotnet add package Apache.Avro --version 1.12.2
```

Update the generator package reference created by installation with `PrivateAssets` and `ExcludeAssets`, and add the `AdditionalFiles` entry. Keep a single reference to each package:

```xml
{% include examples/PackageReferences.xml %}
```

`PrivateAssets` keeps the generator out of your package's public dependencies. `ExcludeAssets` prevents it from becoming a runtime reference. `AdditionalFiles` selects the schemas to compile.

## 3. Add a schema

Create a `schemas` directory in your project and save this as `schemas/user.avsc`:

```json
{% include examples/user.avsc %}
```

The namespace is `example`, the generated type is `User`, and the properties are `Name` and `Email`.

## 4. Use the generated model

Build your application:

```bash
dotnet build
```

Use the generated type wherever your application needs it:

```csharp
{% include examples/Program.cs %}
```

For example, in a console application this prints `Ada <ada@example.com>`. You do not create `User.cs` yourself or run an extra generation command.

## Upgrading from 0.7.x

| Area | How to upgrade |
|:---|:---|
| SDK | Keep .NET SDK 10.0.100 or later for normal consumption. [Native C# unions]({{ '/generated-models/#native-c-unions' | relative_url }}) require .NET 11 or later and a compiler with C# 15 union support. |
| Chr.Avro | Switch to Apache.Avro or standalone models. See [Chr.Avro migration]({{ '/libraries/#migrating-from-chravro' | relative_url }}). |
| Command-line tool | If you used `avro-sg compile` in a preview, use `avro-sg cs` in 0.8.0. See the [CLI guide]({{ '/cli/' | relative_url }}). |
| Diagnostic IDs | Update suppressions and build assertions that use renumbered diagnostics. For example, missing named references changed from `AVROSG0005` to `AVROSG5002`. See [troubleshooting]({{ '/troubleshooting/#common-diagnostics' | relative_url }}). |

- Set any values your C# code previously got from schema-derived property initializers. In C# 11 or later, a non-nullable property can now be `required` even when its Avro field has a default. In older C#, omitting the value can leave it at its CLR default, such as `0` or `null`. [Schema defaults]({{ '/generated-models/#schema-defaults' | relative_url }})
- Remove trailing commas before closing delimiters in IDL declarations if an existing file reports [`AVROSG1007`]({{ '/troubleshooting/#common-diagnostics' | relative_url }}).

## What next?

- [Produce and consume the model with Kafka]({{ '/kafka/' | relative_url }}).
- [Add protocols, IDL, and imports]({{ '/schemas/' | relative_url }}).
- [Customize generated models]({{ '/configuration/' | relative_url }}) or [extend partial types]({{ '/generated-models/#extending-generated-types' | relative_url }}).
- If a type does not appear, follow [Troubleshooting]({{ '/troubleshooting/#no-generated-types' | relative_url }}).
