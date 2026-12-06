$version: "2"

namespace nsmithy.tests.xml

use smithy.framework#ValidationException

/// Shapes the xml tests exercise, generated so the tests use the same schemas a consumer would.
service Fixtures {
    version: "1"
    operations: [UseShapes]
    errors: [ValidationException]
}

operation UseShapes {
    input := {
        catalog: Catalog
        namespacedCatalog: NamespacedCatalog
        buckets: ListAllMyBucketsResult
        person: Person
        note: Note
    }
}

structure Catalog {
    items: ItemList
}

@xmlName("Catalog")
@xmlNamespace(uri: "urn:example")
structure NamespacedCatalog {
    items: ItemList
}

list ItemList {
    member: String
}

structure S3Bucket {
    @xmlName("Name")
    name: String
}

list S3BucketList {
    @xmlName("Bucket")
    member: S3Bucket
}

structure ListAllMyBucketsResult {
    @xmlName("Buckets")
    buckets: S3BucketList
}

structure Address {
    @required
    city: String
}

structure Person {
    @required
    name: String

    @required
    age: Integer

    @required
    address: Address
}

/// Not an error, so its `message` member matches only `<message>`.
structure Note {
    message: String
}
