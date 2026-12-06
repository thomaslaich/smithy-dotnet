$version: "2"

namespace nsmithy.tests.awsquery

use smithy.framework#ValidationException

/// Shapes the awsquery tests exercise, generated so the tests use the same schemas a consumer would.
service Fixtures {
    version: "2020-01-08"
    operations: [SendGreeting]
    errors: [ValidationException]
}

operation SendGreeting {
    input: QueryInput
    output: GreetingOutput
    errors: [GreetingError, NoSuchEntity, RenamedMessageError]
}

structure QueryInput {
    Text: String
    When: Timestamp
    Items: StringList

    @xmlFlattened
    FlatItems: StringList

    Tags: StringMap
    Nested: Nested
}

structure Nested {
    Value: String
}

structure GreetingOutput {
    Greeting: String
}

@error("client")
@httpError(400)
structure GreetingError {
    Message: String
    Detail: String
}

/// Models its message in lower case, as IAM does, while the wire sends `<Message>`.
@error("client")
@httpError(404)
structure NoSuchEntity {
    message: String
}

@error("client")
structure RenamedMessageError {
    @xmlName("ErrorText")
    message: String

    @xmlName("ERRORTEXT")
    diagnostic: String
}

list StringList {
    member: String
}

map StringMap {
    key: String
    value: String
}
