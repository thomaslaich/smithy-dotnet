# Schemas, Serialization, and Validation

The runtime schema model is the contract between generated C# model types and
the runtime libraries that consume them: codecs, protocols, and validators.

The generator emits plain model types plus schemas. A schema describes its
shape and, through generated code, serializes values of that shape: it hands
each member to a *shape serializer* and takes each member from a *shape
deserializer*, in calls typed at the member's static type. Everything that
consumes values implements those two interfaces: each codec for its wire format,
the validator to check constraints, and HTTP bindings to route members to
labels, headers, query parameters, and the body. Adding CBOR, XML, JSON, REST,
rpcv2Cbor, or gRPC behavior therefore never requires regenerating
format-specific code into every shape.

## Goals

- **Fidelity.** The schema model mirrors the Smithy meta-model. Anything the
  model can express is representable: member-level traits on list elements and
  map keys, presence semantics, service structure.
- **One path for values.** Values are read and written only through the
  schema's generated `Serialize` and `Deserialize` methods. There is no second,
  interpretive path.
- **No boxing.** Every value crosses into a serializer at its static type.
- **AOT-safe.** Serialization is generated code and plans are plain data. Nothing
  emits IL or reflects over model types.
- **Pay once.** Each consumer builds its plan for a shape once, shared by every
  operation that reaches the shape. Nothing is resolved per call.

## Layers

1. **Model types** are plain C# values.
2. **Schemas** describe Smithy metadata and serialize values through generated
   methods.
3. **Codecs** implement the shape serializer and deserializer for one wire
   format.
4. **Protocols** map operation schemas to HTTP requests and responses.
5. **The validator** implements a shape serializer that checks constraints.

[layering.md](layering.md) places these among the client, server, and host
layers above them. Only the first two are generated. Codecs, protocols, and the validator
are runtime libraries configured from the generated schemas. For a worked
example of what generation produces, see the
[Quick Start](https://thomaslaich.github.io/smithy-dotnet/getting-started/quick-start/).

## Generated Model Types

Generated model types are plain C# values. They implement no serialization
interface and hold no serializer callbacks. When deserialization needs staged
construction, the generator emits a separate builder type instead of adding
mutable hooks to the model.

A shape's schema lives in a class named after the shape in the child
`Schemas` namespace, generated into its own file: `MenuItem.g.cs` holds the type
a consumer uses, `MenuItem.Schema.g.cs` the schema the runtime serializes it
with. An operation or service has no type of its own, so it gets only the
`.Schema.g.cs` file. Keeping schema classes in their own namespace means a
schema class never clashes with a model type.

```csharp
// MenuItem.g.cs
namespace Example.Pizza;
public sealed record class MenuItem(Food Food, float Price);

// MenuItem.Schema.g.cs
namespace Example.Pizza.Schemas;
public static partial class MenuItemSchema
{
    public sealed class Builder : StructBuilder { /* ... */ }

    public static Schema<MenuItem> Schema { get; } = new GeneratedSchema();

    private sealed class GeneratedSchema() : StructSchema<MenuItem, Builder>(/* ... */)
    {
        // ...
    }
}
```

The model type carries no reference to its schema. Consumers pass the schema
explicitly, as in `JsonCodecFactory.Default.FromSchema(MenuItemSchema.Schema)`.
A generated client passes the operation schema to `SmithyServiceClient.Operation`
when it creates a handle. Static properties provide these references without
a registry, reflection, or a startup scan. The schema class is `partial` so a
project can add members to it without touching generated code.

## Schemas

Every shape is a `Schema`, and every aggregate shape is made of *members*,
exactly as in the Smithy model:

- Structures and unions have named members.
- Lists have a single element member.
- Maps have a key member and a value member.

The schema types live in `NSmithy.Core.Serde`, one file per concern:
`Schema.cs` (the `Schema` bases and `LazySchema<T>`), `PrimitiveSchemas.cs`,
`MemberSchema.cs`, `StructSchema.cs` (with `UnitSchema` and `StructProjection`),
`NullableSchema.cs`, `CollectionSchemas.cs` (lists and maps), `UnionSchema.cs`,
`EnumSchemas.cs`, `EventStreamSchema.cs`, `OperationSchemas.cs`,
`ServiceSchema.cs`, and `Schemas.cs` (the prelude factory).

```csharp
public abstract class Schema
{
    public ShapeId Id { get; }
    public ShapeKind Kind { get; }
    public IReadOnlyDictionary<ShapeId, Trait> Traits { get; }
}

public abstract class Schema<T> : Schema
{
    public abstract void Write<TSerializer>(int member, T value, ref TSerializer serializer)
        where TSerializer : struct, IShapeSerializer, allows ref struct;

    public abstract T Read<TDeserializer>(ref TDeserializer deserializer)
        where TDeserializer : struct, IShapeDeserializer, allows ref struct;
}
```

The non-generic `Schema` and its aggregate interfaces (`IStructSchema.Members`,
`IListSchema.ElementMember`, `IMapSchema.KeyMember`/`ValueMember`,
`IUnionSchema.Cases`) are the whole metadata surface: kind, traits, and
members, which is everything a consumer needs to build its plan. `Schema<T>`
binds a shape to its CLR type `T` and adds the two methods that touch values:
`Write` hands a value to a serializer as member `member` of whatever is being
written, and `Read` takes one from a deserializer.

A scalar is the smallest schema: an id and a kind, no members. The prelude
shapes are therefore shared singletons (`Schemas.String`, `Schemas.Integer`).
One instance serves every integer in every model, because a constraint like
`@range` is declared where the shape is *used*, so it lives on the member.

A structure schema declares its members and implements the generated methods.
Each member's target is a typed static field, so a member is written and read
with one call on its target schema, which also covers nullability and lazy
references:

```csharp
// structure Rating { @required title: String, @range(min: 1, max: 5) score: Integer, author: User }
public static partial class RatingSchema
{
    public sealed class Builder : StructBuilder
    {
        public string? Title { get; set; }
        public int? Score { get; set; }
        public User? Author { get; set; }
    }

    public static Schema<Rating> Schema { get; } = new GeneratedSchema();

    private sealed class GeneratedSchema()
        : StructSchema<Rating, Builder>(
            ShapeId.Parse("example#Rating"),
            [
                new("title", Target0, isRequired: true),
                new("score", Target1, traits: [new Trait(ShapeId.Parse("smithy.api#range"), /* ... */)]),
                new("author", Target2),
            ])
    {
        private static readonly Schema<string?> Target0 = Schemas.NullableReference(Schemas.String);
        private static readonly Schema<int?> Target1 = Schemas.Nullable(Schemas.Integer);
        private static readonly Schema<User?> Target2 =
            Schemas.NullableReference(Schemas.Lazy(() => UserSchema.Schema));

        public override Builder CreateTypedBuilder() => new();

        public override Rating Build(Builder builder) =>
            new(builder.Author, builder.Score, builder.Title ?? throw new MissingRequiredMemberException("title"));

        public override void SerializeMembers<TSerializer>(Rating value, ref TSerializer serializer)
        {
            Target0.Write(0, value.Title, ref serializer);
            Target1.Write(1, value.Score, ref serializer);
            Target2.Write(2, value.Author, ref serializer);
        }

        protected override void DeserializeMember<TDeserializer>(
            Builder builder,
            int index,
            ref TDeserializer deserializer)
        {
            switch (index)
            {
                case 0: builder.Title = Target0.Read(ref deserializer); break;
                case 1: builder.Score = Target1.Read(ref deserializer); break;
                case 2: builder.Author = Target2.Read(ref deserializer); break;
            }
        }
    }
}
```

A union schema derives from `UnionSchema<T>` the same way: it declares its
cases and implements `CaseOf`, `SerializeCase`, and `DeserializeCase` by
switching over the generated variant types. A list or map schema derives from
`ListSchema` or `MapSchema` and implements `SerializeElements` and
`DeserializeElement`, or `SerializeEntries` and `DeserializeEntry`, with its
collection's own accessors. Enums need no generated class; `Schemas.StringEnum`
and `Schemas.IntEnum` build them from their values.

A language that cannot override these generic methods derives from accessor
bases instead. `AccessorStructSchema<T, TBuilder>` takes one `StructMember` per
member (the member's schema, a function that gets it from a value, and one that
sets it on a builder) and implements `SerializeMembers` and `DeserializeMember`
over them. `AccessorUnionSchema<T>` does the same with one `UnionCase` per case,
and `ElementListSchema` and `EntryMapSchema` go through the element or value
schema. The derived class overrides only non-generic members: `Build`, `CaseOf`,
and the collection accessors. `Schemas.Optional` reads and writes a value held in
a type that says whether it is present, such as F#'s `option`. Each member costs
a delegate call and a generic virtual call more than generated straight-line
code.

Every builder derives from `StructBuilder`, which records which members a
reader set. Readers set a member through `StructSchema.ReadMember`, never by
calling `DeserializeMember` directly, so presence is tracked in one place for
every codec and HTTP binding. A defaulted member's builder property starts at
its modeled default, and a value-type member at zero, so the property alone
cannot tell an absent member from a sent one; the builder can.

Whoever reads the last member of a structure calls
`StructSchema.CompleteMembers` before `Build`: a codec at the end of each
structure it reads, and an HTTP protocol once it has read the URI, headers,
query, payload, and body into one builder. On a server, a required member no
reader set fails with `MissingRequiredMemberException`, which the runtime turns
into a modeled error. That includes a required member with a default, which the
spec still requires a caller to send, and a member sent as null, which never
counts as set. The one exception is an empty `@httpPayload`, which keeps the
member's default and counts as sent.

A client is not authoritative for `@required`, so it reads outputs and errors
`WireReadMode.Lenient`. A required member no reader set then takes its zero
value, Smithy's
[client error correction](https://smithy.io/2.0/spec/aggregate-types.html#client-error-correction):
`false`, `0`, an empty string, blob, list, or map, the epoch, a null document,
an enum's unknown value, or a structure filled the same way. A member with a
modeled default keeps it. `CompleteMembers` runs the member's own
`DeserializeMember` against a deserializer that returns zero values, so no
generated code knows about it, and `BuildZeroValue` completes a fresh builder
the same way. A union has no zero value and still fails.

Protocol Buffers is the exception: proto3 leaves a zero value off the wire, so
an absent scalar field says nothing about what the sender meant. Its codec
completes an absent required scalar member as `Lenient` would in either mode
(`StructSchema.CompleteMember`), so it reads as its zero value, or its
modeled default if it has one, and every other member goes through
`CompleteMembers` with the codec's mode, as on any other codec. A
required string enum's ordinal 0 (the synthetic `UNSPECIFIED`) or an unknown
ordinal reads as its unknown value. A singular message field that occurs more
than once is read as the concatenation of its occurrences, which is how
protobuf merges them, and is completed once. A oneof, whether a union's own
message or inlined, keeps its last case, and merges that case's occurrences when
it is a message; a `google.protobuf.Value` merges its `struct_value` or
`list_value` the same way. An absent
repeated or map field reads as an empty collection. Message fields keep proto3
presence: read `Strict`, a missing required structure, timestamp
(`google.protobuf.Timestamp`), or document (`google.protobuf.Value`) still
fails, and read `Lenient` it is filled like any other. A missing required union
fails on both sides. The encoder writes a zero value the caller set rather than
omitting it, which every proto3 parser accepts and which reads back the same:
the same writer serves `optional` fields and oneof cases, whose zero must be on
the wire, and members with a nonzero default, which an omitted zero would turn
back into the default.

For each operation, the generator emits an `OperationSchema<TInput, TOutput>`
that references the input and output schemas, the operation traits, and the
modeled error descriptors. For each service, it emits a `ServiceSchema` with
the service shape id, version, service-level traits, and the errors every
operation of the service can raise.

With `generateMcp`, server generation also gives the generated service
definition the MCP adapter's `ISmithyMcpMetadata`: JSON Schema 2020-12 input
and output documents for each unary operation, and the `smithy.ai#prompts` of
the service and its operations as `ServicePromptDefinition` values. The JSON
Schemas describe NSmithy's canonical JSON document representation
(`@jsonName`, epoch-second timestamps, base64 blobs, unions, and constraints),
not any particular wire protocol, and are what MCP tools consume. Neither
concern touches `ServiceSchema` or `OperationSchema`, and a server generated
without `generateMcp` carries neither.

### Members

A member is the association between a container shape and a target shape, and
it is the one place member-level traits live:

```csharp
public sealed class MemberSchema
{
    public ShapeId Id { get; }
    public string Name { get; }
    public Schema Target { get; }
    public bool IsRequired { get; }

    /// Traits declared on the member itself.
    public IReadOnlyDictionary<ShapeId, Trait> MemberTraits { get; }

    /// Effective trait resolution per the Smithy spec: the member's
    /// declaration supersedes the target shape's. The only place
    /// precedence is implemented.
    public Trait? GetTrait(ShapeId id);
}
```

A member's position in its container's `Members` is its index, the number
generated code passes to the serializer. Only ground truth is stored, each set where the model
declares it: member traits on the member, shape traits on the target.
Effective-value consumers (codecs resolving `@xmlName` or `@timestampFormat`,
the validator reading `@length`) call `GetTrait` and never re-implement
precedence; origin-aware consumers (documentation generation, model diffing)
read `MemberTraits` and `Target.Traits` directly.

A union case, a list element, and a map key and value are members too. Because
map keys are members, a constraint such as `@length` on `map$key` is
representable and validated like any other member trait.

### Recursion

Recursive models form a cyclic schema graph. A schema cannot reference itself
while it is still being constructed, so a member that closes a cycle targets
`Schemas.Lazy(() => NodeSchema.Schema)`, which resolves once on first use and
forwards everything to its target. Generated serialization code references
other schemas directly, so only member metadata needs the indirection.

A consumer cannot walk a cyclic graph eagerly when it builds a plan, so plans
are memoized through `SchemaPlanCache<TPlan>`: a plan is registered for its
shape before its members are built, so a self-reference resolves to the
in-progress plan. The cache keys on the resolved schema, because two references
to the same shape are different objects when one of them is a lazy stand-in.

### Projections

A projection narrows a structure's visible members while keeping the same
container type. REST protocols use one for the body: the members bound to
labels, headers, and query parameters are excluded, and the body codec writes
and reads the rest.

```csharp
var bodyProjection = Schemas.Project(inputSchema, bodyMemberNames);
```

A projection is a member mask evaluated once at construction, so a codec built
for it sees a stable view even when the selection came from a mutable set.

## Traits

Traits are stored as Smithy shape ids plus Smithy `Document` values:

```csharp
public readonly record struct Trait(ShapeId Id, Document Value);
```

Schemas and members carry any Smithy trait; consumers decide which ones they
interpret. REST protocols interpret `@httpLabel`, `@httpHeader`, `@httpPayload`,
and `@timestampFormat`; gRPC ignores HTTP bindings entirely; the validator
interprets constraint traits and nothing else. Each consumer puts its parsing
behind a small helper such as `RestTraits` or `XmlTraits`, so trait ids and
parsing stay centralized while the core model remains open-ended.

Traits consumed at build time stay out of the schemas: `@documentation`,
`@examples`, `@externalDocumentation`, `@deprecated`, `@since`, `@tags`,
`@title`, `@unstable`, `@recommended`, `@suppress`, `@paginated`, `@box`,
`@clientOptional`, `smithy.ai#prompts`, `smithy.waiters#waitable`, and every
trait in the `smithy.rules`, `smithy.test`, `aws.iam`, and `aws.cloudformation`
namespaces. XML doc comments, JSON Schemas, MCP tool descriptions, prompts,
examples, paginators, and waiters are generated from them instead, and
nullability is fixed in the generated types. The C# generator compiles endpoint
rules and context params into an endpoint resolver; F# clients take an explicit
endpoint instead. The endpoint conformance suite reads `@endpointTests` from the
model JSON, not from schemas.

## Presence and Nullability

Presence is a property of the *member position*, never of the target shape:

- `required` is member metadata (`MemberSchema.IsRequired`).
- Modeled defaults are generated code. `CreateTypedBuilder` starts each
  defaulted member at its default, so an absent member keeps it, and each call
  builds new values, so no two objects share a mutable default. A
  `@clientOptional` member gets none: its default belongs to the server.
- `@sparse` is metadata on the list or map schema, declaring that the
  collection holds nullable elements or values.

Nullability lives in the generated code, not in the schema: an optional
`Integer` member is an `int?` property, and generated code writes it only when
it has a value. An absent value is either the member's default or a null:

```csharp
if (value.Elevation is { } elevation)
    serializer.WriteFloat(2, elevation);
else if (serializer.WritesDefault(2))
    serializer.WriteFloat(2, 0f);
else
    serializer.WriteNull(2);
```

Whether a message carries defaults depends on the message, not the shape: a
client's request body leaves unset top-level defaults out, so the service
applies its own, while a response and every nested structure write them.
`WritesDefault` asks the serializer, whose plan knows which message it is
writing. `WriteNull` then lets the serializer omit the member, or write an
explicit null where the format has one.

## Serializing Values

Every call names a member of the shape being serialized by its index and passes
the value at its static type. One call carries both, so the serializer decides
in one place whether to write the member, write an explicit null, or skip it
because it is outside the projection being written.

The serializer and deserializer are `struct` type arguments, so the JIT
compiles the generated methods once per implementation with every call bound
directly: no interface dispatch and no casts per value.

They may also be `ref struct`s, so an implementation can hold a span or a
`Utf8JsonReader` directly; they are always passed by `ref`, never copied or
boxed.

The JSON deserializer is one. It reads forward-only off a `Utf8JsonReader`
without building a document first. A `ref` field cannot refer to a `ref struct`,
so one deserializer owns the reader for the whole payload, and a nested value is
read through the same instance (`ref this`) with the plan of its member swapped
in. A union looks ahead on a copy of the reader, which is a cheap value copy.

The XML deserializer reads an element at a time with an `XmlReader`. It reads
simple values as text and walks aggregate values in document order. Element
names match by local name. The first occurrence wins, except that an error's
exact `message` name takes precedence over a case-insensitive match.

- Each flattened list or map has one builder. Interleaved items append to that
  builder, and the enclosing structure completes each collection once, even
  when it has no items.
- When a map value precedes its key, the reader saves the text for a simple
  value or buffers an aggregate in an `XElement`. It skips entries without keys.
- When a member has the same name as the enclosing element, the reader buffers
  that element. If no child matches, the element itself supplies the value.
  A recursive member must consume a child to avoid rereading the same element
  indefinitely.

`XmlCodecFactory` returns `IXmlCodec<T>` and `IXmlProjectionCodec<T, TBuilder>`.
Their `XmlReader` overloads leave the reader just past the selected element.
`XmlPayload` opens and navigates the reader. The query protocols read a result
or error in place, and restXml can read an error inside `<ErrorResponse>`.
The protocols and the memory overloads finish reading the document so they
still reject truncated or malformed XML after the value.

`XmlReader` honors a byte order mark or an XML encoding declaration and
defaults to UTF-8.

Collections and unions use the same calls. A list element is member 0 of the
list, a map key and value are members 0 and 1, and a union writes its one case
under the case's index:

```csharp
// A list schema for `list Names { member: String }`
public void SerializeElements<TSerializer>(Names value, ref TSerializer serializer)
{
    foreach (var item in value.Values)
    {
        element.Write(0, item, ref serializer);
    }
}

public void DeserializeElement<TDeserializer>(List<string> builder, ref TDeserializer deserializer) =>
    builder.Add(element.Read(ref deserializer));
```

The deserializer drives a structure read. It walks its input (JSON properties,
XML elements and attributes, CBOR keys, protobuf field numbers, HTTP headers),
maps each to a member index, and calls the generated `DeserializeMember`, so
input order is irrelevant. `StructSchema<T, TBuilder>.Read` hands the schema to
`deserializer.ReadStruct`, which creates the builder, fills it member by member,
and finalizes it with `Build`. Lists, maps, and unions work the same way: the
deserializer finds each element, entry, or case and calls back into the schema's
`DeserializeElement`, `DeserializeEntry`, or `DeserializeCase`.

`IShapeSerializer` and `IShapeDeserializer` have one method per simple shape
kind (`WriteString`, `ReadInteger`, `WriteTimestamp`, and so on), enum value
methods, `WriteStruct`/`ReadStruct` and their list, map, and union counterparts
for a nested aggregate through its schema, and
`WriteEventStream`/`ReadEventStream` for an event-stream member (see [streaming.md](streaming.md)). A nested write creates a child
serializer positioned on the nested shape's plan, so generated code never
tracks where it is.

## Plans

Each implementation of `IShapeSerializer` or `IShapeDeserializer` keeps a *plan*:
per-shape tables of the metadata it needs, indexed by member position and
built once from the schema graph. Building one is a walk of the non-generic
schema (`Kind`, `Members`, `Member.Target`, traits) that switches on the shape
kind. Each table links to the tables of its members' targets, so a nested write
switches tables without a lookup, and a recursive shape links back to its own
table.

- A JSON plan holds each member's pre-encoded property name (honoring
  `@jsonName`) and timestamp format.
- An XML plan holds element and attribute names, flattening, and namespaces.
- A protobuf plan holds field numbers and packing, and inlines a union's cases
  into the enclosing message.
- The validator's plan holds each member's constraints.
- An HTTP binding plan holds each member's binding: label, header, query
  parameter, payload, status code, or body.

A plan builder rejects a shape kind its format cannot represent, such as an
event stream in a JSON body, when the plan is built rather than when a value is
written.

### Shared plans

A generated client creates a handle for each supported operation in its
constructor. A server prepares its operations when it is mapped. Each operation
uses input, output, and error codecs and a validator. Operations that share a
shape also share its plan. Each consumer keeps its plans in a
`SchemaPlanCache<TPlan>` owned by the component that configures the plans.
A `JsonCodecFactory` instance owns one, because
its trait and number settings change the plans; the CBOR and Protobuf factories
are single instances that own one each; and XML codecs and validators share one
each, because nothing in their plans depends on a setting. A codec keeps what
is its own outside the shared plan: the root member and its traits, the
discriminator, a projection's member mask (a copy of the shape plan's members
with an exclusion mask), the read mode, and whether top-level defaults are
written.

Clients are constructed concurrently, so the cache is thread-safe. A build holds
the cache's lock from the root to the last member. A plan is registered before
its members are built, so holding the lock is what keeps another thread from
seeing one half built. Once built, a plan is only read, so serializing takes no
lock. A build that throws discards every plan it registered. What depends on
other plans is settled when the outermost build completes: a protobuf message's
field table, which takes in an inlined union's cases, and whether anything below
a shape can fail validation, which is iterated to a fixed point because an edge
that closes a cycle reads a plan still being built. Plans are held weakly by
schema, so a cache does not keep a collectible assembly's schemas alive.

Creating an operation protocol compiles its codecs, except for the codec of a REST
`@httpPayload` member, which is compiled on first use because only then is the
payload's value type in scope. Each REST operation has its own plans for its
input, output, and modeled errors.
`just bench-construction` measures client construction and server setup for a
60-operation service.

## Codec Model

A codec implements the shape serializer and deserializer for one wire format.

```csharp
public interface ICodec<TValue>
{
    byte[] Serialize(TValue value);
    void Serialize(TValue value, IBufferWriter<byte> destination);
    TValue Deserialize(ReadOnlyMemory<byte> payload);
}

public interface IProjectionCodec<TValue, in TBuilder>
{
    byte[] Serialize(TValue value);
    void Serialize(TValue value, IBufferWriter<byte> destination);
    void ReadInto(ReadOnlyMemory<byte> payload, TBuilder builder);
}

public interface ICodecFactory
{
    ICodec<T> FromSchema<T>(Schema<T> schema, CodecFactoryOptions? options = null);
    ICodec<T> FromMember<T>(Member member, Schema<T> target, CodecFactoryOptions? options = null);
}

public interface IProjectionCodecFactory : ICodecFactory
{
    IProjectionCodec<T, TBuilder> FromProjection<T, TBuilder>(
        StructProjection<T, TBuilder> projection,
        CodecFactoryOptions? options = null);
}
```

```csharp
var personCodec = JsonCodecFactory.Default.FromSchema(PersonSchema.Schema);
var json = personCodec.Serialize(person);
var roundTrip = personCodec.Deserialize(json);

var bodyCodec = JsonCodecFactory.Default.FromProjection(bodyProjection);
var body = bodyCodec.Serialize(input);
```

A codec accepts a `ReadOnlyMemory<byte>` slice of a larger buffer, such as a
gRPC frame or event stream message. `Utf8JsonReader` and the protobuf reader
take the span, and `CborReader` holds its input as memory. `XmlReader` reads
a stream over an array segment and copies memory only when it has no backing
array. A `byte[]` converts implicitly to `ReadOnlyMemory<byte>`.
The memory must stay unchanged until the read
returns. Decoded values do not alias it: every format copies a blob, strings
are new, and a JSON document parses into its own copy. A caller can therefore
read from a pooled buffer and return it once the read returns.

Each format exposes one factory: `JsonCodecFactory`, `XmlCodecFactory`,
`CborCodecFactory`, and `ProtoCodecFactory`, in the `NSmithy.Codecs.*`
packages. JSON, XML, and CBOR implement `IProjectionCodecFactory`; Protobuf
implements only `ICodecFactory`, because gRPC always encodes complete messages.
`FromMember` applies traits declared on the member, for a payload member whose
traits control its target's wire representation (`@xmlName`,
`@timestampFormat`).

A codec reads `WireReadMode.Strict`, as a server reads, unless
`CodecFactoryOptions.ReadMode` says otherwise. The protocols pass
`WireReadMode.Lenient` for what a client reads: a `date-time` with a UTC
offset is accepted, and a required member nobody set takes its zero value. A
reader that does not say which side it is on therefore keeps the server's
rules.

A projection codec reads into a builder rather than producing a value. A
protocol creates one builder per request, lets the HTTP binding deserializer and
the body codec set the members they own, and finalizes the builder once.

Codecs handle body-format concerns: names, timestamp formats, enum values,
sparse collections, documents, and protobuf field numbers. They do not build
HTTP requests, expand URI labels, choose headers, or map status codes; those
belong to protocols.

## Validation

The server enforces the constraint traits: `@required`, `@length`, `@range`,
`@pattern`, `@uniqueItems`, and enum membership. The validator is a shape
serializer: validating a value means serializing it into the validator, whose
plan checks each member's constraints as the value is written and collects
every violation.

```csharp
ISmithyValidator<T>? validator = SmithyValidator.FromSchema(inputSchema);
```

Each `ServerOperation<TInput, TOutput>` compiles its input validator once.
The server runtime uses it before calling the handler, both after HTTP
deserialization and for decoded inputs such as MCP tool arguments. For
streaming requests it checks the initial members and skips the event stream
or streaming blob, leaving the stream for the handler.

A subgraph with no reachable constraints is skipped, and a schema with no
constraints at all yields no validator, so unconstrained operations pay nothing
per request.

A validator reports all violations in one pass. Each violation carries a JSON
Pointer into the value (`/tags/2`, `/attributes/color`), tracked by the
validator as nested writes descend, and a message, matching the path
`smithy.framework#ValidationExceptionField` documents, so a caller can correct
every problem from a single response.

Generated enum types stay open, so an unrecognized value deserializes rather
than throwing and a client is not broken by a server that added a member. The
server is where that openness stops: the validator checks each written enum
value against the values the schema carries.

`@uniqueItems` compares elements by their canonical encoding: each element is
serialized with the CBOR codec, with map entries sorted by key, and duplicates
are equal byte sequences. Equality is therefore the model's equality, not
.NET's: a blob is a `byte[]` and a generated structure holding a list compares
that member by reference, so .NET equality would let duplicates through.

A missing `@required` member is detected during deserialization, where the
builder is finalized. Every other constraint is checked by the validator after
deserialization and before the handler runs.

### ValidationException

Violations become `smithy.framework#ValidationException`, a modeled error
carrying a message and a `fieldList` of path/message pairs. Every operation
schema carries this error implicitly (a model that declares it explicitly keeps
its own registration), so protocols serialize it like any other modeled error,
and generated clients deserialize it into the typed exception with no special
casing. Handlers never see invalid input.

Clients do not pre-validate inputs; see
[Client-side constraint validation](#client-side-constraint-validation).

## Protocol Model

Protocols map operation schemas to HTTP messages. The interfaces live in
`NSmithy.Http`; [http-interfaces.md](http-interfaces.md) covers how an
`IProtocol` is applied to a service and then to each operation.

```csharp
public interface IClientOperationProtocol<TInput, TOutput>
{
    SmithyHttpRequest SerializeRequest(
        TInput input,
        CancellationToken cancellationToken = default);

    ValueTask<TOutput> DeserializeResponseAsync(
        SmithyHttpClientResponse response,
        CancellationToken cancellationToken = default);

    ValueTask<ResponseError?> ReadErrorAsync(
        SmithyHttpClientResponse response,
        CancellationToken cancellationToken = default);
}

public interface IServerOperationProtocol<TInput, TOutput>
{
    bool StreamsRequestBody { get; }

    ValueTask<TInput> DeserializeRequestAsync(
        SmithyHttpRequest request,
        CancellationToken cancellationToken = default);

    SmithyHttpServerResponse SerializeResponse(
        TOutput output,
        CancellationToken cancellationToken = default);

    bool TrySerializeError(Exception exception, out SmithyHttpServerResponse response);
}
```

`IServiceProtocol` hands out each side on its own, as two separate classes. What
both sides need (codecs, the request path, the operation's modeled errors) is
compiled into one operation plan, and each side adds only what it uses:

| Protocol | Plan | Client | Server |
| --- | --- | --- | --- |
| REST | `RestOperationPlan` | `RestClientOperationProtocol` | `RestServerOperationProtocol` |
| RPC v2 | `RpcV2OperationPlan` | `RpcV2ClientOperationProtocol` | `RpcV2ServerOperationProtocol` |
| gRPC | `GrpcOperationPlan` | `GrpcClientOperationProtocol` | `GrpcServerOperationProtocol` |

The client compiles the modeled-error deserializer and, for REST and RPC v2, the
request transforms; the server compiles the modeled-error serializer. An RPC v2
or gRPC plan holds, per direction, a codec for a single message or an
event-stream plan. awsJson, awsQuery, and ec2Query have a client side only.

Every protocol-specific wire decision lives behind these interfaces, so
generated clients and servers have no protocol-specific branches:

- **Request path.** REST reads the `@http` trait and substitutes labels from
  the input. rpcv2Cbor derives `/service/{Service}/operation/{Operation}` from
  the shape names. gRPC uses `/{package}.{Service}/{Method}`.
- **Body codec.** restJson1 uses JSON, restXml XML, rpcv2Cbor CBOR, and gRPC
  Protobuf.
- **Error discrimination.** `ReadErrorAsync` decides whether a response is an
  error and which error it is in one call, so the two cannot disagree. It
  returns null for a response that is not an error: an HTTP status below 400
  for every protocol but gRPC, a zero `grpc-status` trailer for gRPC. Otherwise
  it returns a `ResponseError` holding the modeled exception, if any, and the
  error code. REST reads `X-Amzn-Errortype`, `__type`, or `code`; rpcv2Cbor
  reads `__type` from the CBOR body; awsQuery reads the `Code` element; gRPC
  reads a shape-id trailer.

Modeled-error handling is compiled with the operation, symmetrically on both
sides. A protocol supplies an `IErrorReaderCompiler` and an
`IErrorWriterCompiler`, each a single generic method that compiles one error
with its CLR type in scope. `ModeledErrorSerializer.Compile` applies the writer
to every modeled error of the operation, and `TrySerialize` answers which error
an exception is. `ModeledErrorDeserializer.Compile` applies the reader, with the
protocol's discriminator and a `ModeledErrorPolicy`, and `Read` answers which
modeled error a response is and what code it carries. `CodecErrorReader` covers
protocols whose error payload is the whole error structure in the body codec's
format. A REST body codec factory reads an error's body through
`IRestBodyCodecFactory.ReadErrorBody`. Its default implementation passes
`PrepareErrorBody`'s result to the projection codec. restXml overrides it to
read an error directly from inside `<ErrorResponse>`.

The policy names how a response resolves when its discriminator names no error:

- `DiscriminatorOrHttpStatus` (REST, AWS JSON, AWS Query): the error whose HTTP
  status the response has, else the first modeled error unless the body is
  empty.
- `DiscriminatorRequired` (rpcv2Cbor, rpcv2Json, gRPC): no modeled error.

A discriminator that names an error the operation does not model resolves to
none, whatever the status. `WithQueryErrorCode()` reads the error code from an
`x-amzn-query-error` header first, for an `@awsQueryCompatible` service. An
optional wire-code function matches an error by a code other than its shape
name, which AWS Query takes from `awsQueryError`; AWS Query also passes error
schemas whose status `awsQueryError` overrides. `ReadHttpError` applies the
HTTP-status rule and `Read` resolves a response already known to be an error,
which gRPC uses after checking `grpc-status`.

`ModeledErrorDeserializer` also holds the helpers discriminators share:
`TryGetFirstHeaderValue` reads a header case-insensitively, and
`NormalizeErrorType` strips a `ns#` prefix and a `:` suffix. restJson1 and
simpleRestJson read the error type through one JSON reader in
`NSmithy.Protocols.RestJson`, which differs between them only in the header it
reads and in whether it falls back to the body's `code` member.

### HTTP bindings

`NSmithy.Protocols.Rest` holds the REST wire format, shared by restJson1,
simpleRestJson, and restXml. They differ only in their `RestDialect`: the
`IRestBodyCodecFactory` they supply, how they read the error discriminator,
whether a string or enum payload is raw text, the header a server names a
modeled error in, and whether a server requires a declared `Content-Type`.

In Smithy, an HTTP binding is where a member goes: a label, a query parameter,
a header, the status code, the payload, or the body. `RestStructPlan` compiles
one structure's bindings into an `HttpMemberPlan` per member. The REST protocol
serializes an input or output through an *HTTP binding serializer*, which looks
up each member's plan. It substitutes labels in the URI, formats header and
query values, sets the response status, and writes an `@httpPayload` member
as the message body. The projection codec writes members assigned to the
structured body. The HTTP binding deserializer reads
labels, headers, and query parameters into the builder through the generated
`DeserializeMember`, and the body codec reads the body into the same builder.

`RestOperationPlan` is one operation's compiled layout: method, URI template,
success status, media types, and the input and output struct plans with their
body codecs. `RestServiceProtocol` compiles one plan per operation and side,
and hands it to a `RestClientOperationProtocol` or a
`RestServerOperationProtocol`:

- The client side writes the request and reads the response and modeled
  errors, with codecs that read leniently.
- The server side reads the request with strict codecs and checks the
  request and response media types. It writes the response. restJson1 and
  simpleRestJson also write modeled errors and malformed-request responses.

Helpers both sides or the error paths share are named for what they do:
`RestResponseReader` and `RestResponseWriter` for a response read or written
by a struct plan, `RestErrorReader` and `RestErrorWriter` for modeled errors,
`PayloadMediaType` for a payload's media type, and `EventStreamPayloadReader`
for an event-stream payload.

### HTTP binding values

HTTP labels, query parameters, and headers are strings formatted by Smithy HTTP
binding rules, not by a body codec:

- Strings and enums are written as their string values.
- Numbers and booleans use Smithy string representations.
- Floats and doubles support `NaN`, `Infinity`, and `-Infinity`.
- Timestamps use the member's timestamp format, defaulting to `http-date` for
  headers and `date-time` elsewhere.
- `@mediaType` strings are base64-encoded.
- Header lists are comma-separated with RFC 7230 quoting and escaping.

## Alternatives Considered

### Consumers as schema folds

Every consumer could walk the schema graph through a generic visitor and compile
a tree of typed nodes: readers and writers for a codec, checkers for the
validator, accessors for HTTP bindings. That needs a schema visitor with a case
per shape kind, a tower of member interfaces typed over container, builder, and
value so each node can read and write its member, and getter and setter
delegates on every member of every generated schema. Each consumer then
reimplements the same walk with its own typed node classes for every shape
kind, and a structure's per-member nodes can only be stored as `object` and
cast back on each value. Rejected: generated serialization methods make the
walk a single generated method per shape, leave each consumer only its own
concern, and keep the schema itself non-generic metadata.

### Fluent schema builders

Schemas could be assembled with a fluent builder, one call per member, as a
convenience over subclassing. Rejected: the serialization methods are generic
over the serializer, and a generic method cannot be a lambda or delegate, so a
builder could describe only metadata, which the base-class constructor already
takes as a member list. Every schema is therefore a class that declares its
members and implements its serialization methods, and tests build theirs from a
Smithy model through the same code generator as any consumer.

### Reflection-based serialization

Scanning properties at runtime via reflection is common in .NET serializers.
Rejected: reflection loses Smithy member metadata unless the model carries
serializer-specific attributes, multiple protocols would need competing
attributes or converters on the same type, and it rules out precomputed plans.

### Format-specific generated serializers

The generator could emit a JSON, CBOR, or XML serializer per shape, as
`System.Text.Json` source generation does. Rejected: it couples generated code
to specific wire formats, adding a codec would require regenerating every
model, and protocol projections would still need to redirect member writes.
The generated serialization methods are format-agnostic: they know only member
indices and CLR types, and every codec uses the same ones.

### Serialization methods on the model type

The model type could implement the serialization interface itself, as
smithy-java's generated shapes implement `SerializableStruct`. Rejected: it
puts serialization members on a type that is otherwise a plain value, and the
schema would still be needed separately for metadata. The schema class owns
both.

### Protocol locations in core schema metadata

Core member metadata could store a normalized location such as `Body`, `Header`,
`Query`, or `Label`. Rejected: one Smithy model serves multiple protocols, and
location is a protocol's interpretation of traits, not a property of the shape.

### An erased object-shaped schema surface

Schemas could expose `object`-typed accessors and builders so heterogeneous
infrastructure can read and construct values without knowing the CLR type.
Rejected: anything built on that surface boxes and casts on the hot path, and
keeping it alongside the generated methods means two behaviors to keep
identical.

### Trait overlays instead of members

List and map elements could be modeled as plain target schemas, with
member-level traits merged onto a wrapping schema at construction. Rejected in
favor of first-class members with a resolution helper, which keeps precedence in
one place while also representing trait origin, map-key traits, and the member
itself as a node. An overlay erases those.

### A materialized merged trait view

Members could carry a third trait collection: the member-over-target merge,
computed at construction. Rejected: trait resolution already runs once per
consumer plan, so caching the merge buys nothing on the hot path, and the merge
cannot represent origin. A member re-declaring a trait with the target's value
is indistinguishable from declaring nothing.

### Presence as nullable wrapper schemas

Optionality could be expressed by wrapping target schemas in nullable adapters.
Rejected: presence is positional in Smithy, so required, optional, and defaulted
all belong to the member, and CLR nullability belongs to the generated code that
reads and writes the value.

### Generated typed trait classes

Generating a CLR type for every Smithy trait would give consumers strongly
typed property access. Rejected: it expands the generated surface, makes vendor
traits a special case, and traits such as `@http` and `@timestampFormat` still
need interpretation by the component that owns their semantics.

### Registry-based schema discovery

A global registry mapping CLR types to schemas supports lookup from
non-generic contexts. Rejected: it requires registration at startup, fails at
runtime rather than compile time, and interacts badly with trimming. Schemas are
referenced through the generated sibling class instead.

### Client-side constraint validation

Clients could validate inputs against constraint traits before serialization.
Rejected: the server is the authority on constraints. A client pinned to an
older model would reject inputs a loosened server-side constraint now allows,
so validation skew punishes exactly the callers who cannot regenerate. Server
enforcement gives every caller, generated client or hand-written request alike,
the same modeled `ValidationException` for the same invalid input, and clients
must handle that error anyway.
