$version: "2"

namespace nsmithy.tests.crc32

use aws.api#service
use aws.protocols#awsJson1_0

/// A service with DynamoDB's SDK id, whose responses carry x-amz-crc32.
@awsJson1_0
@service(sdkId: "DynamoDB")
service Tables {
    version: "2012-08-10"
    operations: [ListTables]
}

operation ListTables {
    input := {}
    output := {
        TableNames: TableNames
    }
}

list TableNames {
    member: String
}
