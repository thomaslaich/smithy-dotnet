$version: "2"

namespace nsmithy.tests.restxml

use aws.protocols#restXml
use smithy.framework#ValidationException

/// Shapes the restXml tests exercise, generated so the tests use the same schemas a consumer would.
@restXml
service Fixtures {
    version: "2013-04-01"
    operations: [GetHostedZone]
    errors: [ValidationException]
}

@readonly
@http(method: "GET", uri: "/zones/{Id}")
operation GetHostedZone {
    input := {
        @required
        @httpLabel
        Id: String
    }

    output := {
        Name: String
    }

    errors: [NoSuchHostedZone]
}

/// Models its message in lower case, as Route 53 does, while the wire sends `<Message>`.
@error("client")
@httpError(404)
structure NoSuchHostedZone {
    message: String
}
