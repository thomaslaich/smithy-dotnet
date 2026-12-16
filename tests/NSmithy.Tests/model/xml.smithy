$version: "2"

namespace nsmithy.tests.xml

use smithy.framework#ValidationException

/// Shapes the xml tests exercise, generated so the tests use the same schemas a consumer would.
service Fixtures {
    version: "1"
    operations: [UseShapes]
    errors: [ValidationException, Oops]
}

operation UseShapes {
    input := {
        catalog: Catalog
        namespacedCatalog: NamespacedCatalog
        buckets: ListAllMyBucketsResult
        person: Person
        note: Note
        bag: Bag
        bags: BagMap
        chain: Chain
        echo: Echo
        tally: Tally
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

/// Read forward-only: flattened items split by other elements, entries with the value first.
structure Bag {
    @xmlAttribute
    id: String

    @xmlAttribute
    @xmlName("xsi:kind")
    kind: String

    @xmlFlattened
    item: ItemList

    other: String

    @xmlFlattened
    @xmlName("Entry")
    entries: StringMap

    map: StringMap

    choice: Choice
}

map BagMap {
    key: String
    value: Bag
}

structure Chain {
    next: Chain
    label: String
}

map StringMap {
    key: String
    value: String
}

union Choice {
    a: String
    b: Integer
}

/// A required flattened list, present even without items.
structure Tally {
    @required
    @xmlFlattened
    count: ItemList
}

/// Its member is named like its own element, which holds the member when no child does.
structure Echo {
    @xmlName("Echo")
    text: String
}

/// An error's `message` member matches `<Message>` too, but `<message>` first.
@error("client")
structure Oops {
    message: String
}
