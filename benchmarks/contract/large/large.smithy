$version: "2"

// Synthetic, AWS-sized service for the construction benchmark: 12 resources with
// five operations each, all sharing tags, a recursive attribute value, filters,
// and the service's errors, as real AWS models do. Only binding the client or
// server is measured; no request is sent.
namespace nsmithy.bench.large

use alloy.proto#grpc
use alloy.proto#protoIndex
use alloy.proto#protoWrapped
use aws.protocols#restJson1
use aws.protocols#restXml
use smithy.framework#ValidationException
use smithy.protocols#rpcv2Cbor

@restJson1
@restXml
@rpcv2Cbor
@grpc
service LargeService {
    version: "2026-12-07"
    operations: [
        CreateWidget
        GetWidget
        UpdateWidget
        DeleteWidget
        ListWidgets
        CreateGadget
        GetGadget
        UpdateGadget
        DeleteGadget
        ListGadgets
        CreateSprocket
        GetSprocket
        UpdateSprocket
        DeleteSprocket
        ListSprockets
        CreateBucket
        GetBucket
        UpdateBucket
        DeleteBucket
        ListBuckets
        CreatePipeline
        GetPipeline
        UpdatePipeline
        DeletePipeline
        ListPipelines
        CreateCluster
        GetCluster
        UpdateCluster
        DeleteCluster
        ListClusters
        CreateVolume
        GetVolume
        UpdateVolume
        DeleteVolume
        ListVolumes
        CreateSnapshot
        GetSnapshot
        UpdateSnapshot
        DeleteSnapshot
        ListSnapshots
        CreateFunction
        GetFunction
        UpdateFunction
        DeleteFunction
        ListFunctions
        CreateQueue
        GetQueue
        UpdateQueue
        DeleteQueue
        ListQueues
        CreateTopic
        GetTopic
        UpdateTopic
        DeleteTopic
        ListTopics
        CreateStream
        GetStream
        UpdateStream
        DeleteStream
        ListStreams
    ]
    errors: [
        AccessDeniedException
        ThrottlingException
        InternalServerException
        ValidationException
    ]
}

@error("client")
@httpError(403)
structure AccessDeniedException {
    @protoIndex(1)
    message: String
}

@error("client")
@httpError(429)
@retryable(throttling: true)
structure ThrottlingException {
    @protoIndex(1)
    message: String

    @protoIndex(2)
    retryAfterSeconds: Integer
}

@error("server")
@httpError(500)
structure InternalServerException {
    @protoIndex(1)
    message: String

    @protoIndex(2)
    requestId: String
}

@error("client")
@httpError(404)
structure ResourceNotFoundException {
    @protoIndex(1)
    message: String

    @protoIndex(2)
    resourceId: String

    @protoIndex(3)
    resourceType: String
}

@error("client")
@httpError(409)
structure ConflictException {
    @protoIndex(1)
    message: String

    @protoIndex(2)
    resourceId: String
}

@error("client")
@httpError(402)
structure ServiceQuotaExceededException {
    @protoIndex(1)
    message: String

    @protoIndex(2)
    quotaCode: String

    @protoIndex(3)
    serviceCode: String
}

@length(min: 1, max: 128)
@pattern("^[a-zA-Z0-9-_]+$")
string ResourceId

@length(min: 1, max: 256)
string ResourceName

@length(min: 1, max: 2048)
string Arn

@length(min: 1, max: 64)
string ClientToken

string NextToken

@range(min: 1, max: 1000)
integer MaxResults

enum ResourceStatus {
    CREATING
    ACTIVE
    UPDATING
    DELETING
    FAILED
}

structure Tag {
    @required
    @length(min: 1, max: 128)
    @protoIndex(1)
    key: String

    @required
    @length(max: 256)
    @protoIndex(2)
    value: String
}

@length(max: 50)
list TagList {
    member: Tag
}

map TagMap {
    key: String
    value: String
}

list StringList {
    member: String
}

union AttributeValue {
    @protoIndex(1)
    s: String

    @protoIndex(2)
    n: String

    @protoIndex(3)
    b: Blob

    @protoIndex(4)
    bool: Boolean

    @protoWrapped
    @protoIndex(5)
    ss: StringList

    @protoWrapped
    @protoIndex(6)
    l: AttributeValueList

    @protoWrapped
    @protoIndex(7)
    m: AttributeMap

    @protoIndex(8)
    null: Boolean
}

list AttributeValueList {
    member: AttributeValue
}

map AttributeMap {
    key: String
    value: AttributeValue
}

structure Filter {
    @required
    @protoIndex(1)
    name: String

    @required
    @protoIndex(2)
    values: StringList
}

list FilterList {
    member: Filter
}

structure EncryptionSettings {
    @protoIndex(1)
    enabled: Boolean

    @protoIndex(2)
    kmsKeyId: Arn

    @protoIndex(3)
    algorithm: String
}

structure NetworkSettings {
    @protoIndex(1)
    subnetIds: StringList

    @protoIndex(2)
    securityGroupIds: StringList

    @protoIndex(3)
    publicAccess: Boolean
}

structure LoggingSettings {
    @protoIndex(1)
    enabled: Boolean

    @protoIndex(2)
    destination: Arn

    @protoIndex(3)
    level: String

    @protoIndex(4)
    retentionDays: Integer
}

structure CommonSettings {
    @protoIndex(1)
    encryption: EncryptionSettings

    @protoIndex(2)
    network: NetworkSettings

    @protoIndex(3)
    logging: LoggingSettings

    @protoIndex(4)
    attributes: AttributeMap
}


structure Widget {
    @required
    @protoIndex(1)
    widgetId: ResourceId

    @required
    @protoIndex(2)
    arn: Arn

    @required
    @protoIndex(3)
    name: ResourceName

    @required
    @protoIndex(4)
    status: ResourceStatus

    @protoIndex(5)
    description: String

    @protoIndex(6)
    createdAt: Timestamp

    @protoIndex(7)
    updatedAt: Timestamp

    @protoIndex(8)
    tags: TagList

    @protoIndex(9)
    labels: TagMap

    @protoIndex(10)
    settings: CommonSettings

    @protoIndex(11)
    attributes: AttributeMap

    @protoIndex(12)
    capacity: Integer

    @protoIndex(13)
    sizeBytes: Long
}

structure WidgetSummary {
    @required
    @protoIndex(1)
    widgetId: ResourceId

    @required
    @protoIndex(2)
    arn: Arn

    @required
    @protoIndex(3)
    name: ResourceName

    @required
    @protoIndex(4)
    status: ResourceStatus

    @protoIndex(5)
    createdAt: Timestamp

    @protoIndex(6)
    tags: TagList
}

list WidgetSummaryList {
    member: WidgetSummary
}

@idempotent
@http(method: "PUT", uri: "/widgets")
operation CreateWidget {
    input := {
        @required
        @protoIndex(1)
        name: ResourceName

        @protoIndex(2)
        description: String

        @protoIndex(3)
        tags: TagList

        @protoIndex(4)
        labels: TagMap

        @protoIndex(5)
        settings: CommonSettings

        @protoIndex(6)
        attributes: AttributeMap

        @protoIndex(7)
        capacity: Integer

        @idempotencyToken
        @protoIndex(8)
        clientToken: ClientToken
    }

    output := {
        @required
        @protoIndex(1)
        widget: Widget
    }

    errors: [
        ConflictException
        ServiceQuotaExceededException
    ]
}

@readonly
@http(method: "GET", uri: "/widgets/{widgetId}")
operation GetWidget {
    input := {
        @required
        @httpLabel
        @protoIndex(1)
        widgetId: ResourceId
    }

    output := {
        @required
        @protoIndex(1)
        widget: Widget
    }

    errors: [
        ResourceNotFoundException
    ]
}

@http(method: "PATCH", uri: "/widgets/{widgetId}")
operation UpdateWidget {
    input := {
        @required
        @httpLabel
        @protoIndex(1)
        widgetId: ResourceId

        @protoIndex(2)
        description: String

        @protoIndex(3)
        tags: TagList

        @protoIndex(4)
        labels: TagMap

        @protoIndex(5)
        settings: CommonSettings

        @protoIndex(6)
        attributes: AttributeMap

        @protoIndex(7)
        capacity: Integer
    }

    output := {
        @required
        @protoIndex(1)
        widget: Widget
    }

    errors: [
        ResourceNotFoundException
        ConflictException
    ]
}

@idempotent
@http(method: "DELETE", uri: "/widgets/{widgetId}")
operation DeleteWidget {
    input := {
        @required
        @httpLabel
        @protoIndex(1)
        widgetId: ResourceId
    }

    output := {}

    errors: [
        ResourceNotFoundException
        ConflictException
    ]
}

@http(method: "POST", uri: "/widgets/search")
operation ListWidgets {
    input := {
        @protoIndex(1)
        filters: FilterList

        @httpQuery("maxResults")
        @protoIndex(2)
        maxResults: MaxResults

        @httpQuery("nextToken")
        @protoIndex(3)
        nextToken: NextToken
    }

    output := {
        @required
        @protoIndex(1)
        items: WidgetSummaryList

        @protoIndex(2)
        nextToken: NextToken
    }
}

structure Gadget {
    @required
    @protoIndex(1)
    gadgetId: ResourceId

    @required
    @protoIndex(2)
    arn: Arn

    @required
    @protoIndex(3)
    name: ResourceName

    @required
    @protoIndex(4)
    status: ResourceStatus

    @protoIndex(5)
    description: String

    @protoIndex(6)
    createdAt: Timestamp

    @protoIndex(7)
    updatedAt: Timestamp

    @protoIndex(8)
    tags: TagList

    @protoIndex(9)
    labels: TagMap

    @protoIndex(10)
    settings: CommonSettings

    @protoIndex(11)
    attributes: AttributeMap

    @protoIndex(12)
    capacity: Integer

    @protoIndex(13)
    sizeBytes: Long
}

structure GadgetSummary {
    @required
    @protoIndex(1)
    gadgetId: ResourceId

    @required
    @protoIndex(2)
    arn: Arn

    @required
    @protoIndex(3)
    name: ResourceName

    @required
    @protoIndex(4)
    status: ResourceStatus

    @protoIndex(5)
    createdAt: Timestamp

    @protoIndex(6)
    tags: TagList
}

list GadgetSummaryList {
    member: GadgetSummary
}

@idempotent
@http(method: "PUT", uri: "/gadgets")
operation CreateGadget {
    input := {
        @required
        @protoIndex(1)
        name: ResourceName

        @protoIndex(2)
        description: String

        @protoIndex(3)
        tags: TagList

        @protoIndex(4)
        labels: TagMap

        @protoIndex(5)
        settings: CommonSettings

        @protoIndex(6)
        attributes: AttributeMap

        @protoIndex(7)
        capacity: Integer

        @idempotencyToken
        @protoIndex(8)
        clientToken: ClientToken
    }

    output := {
        @required
        @protoIndex(1)
        gadget: Gadget
    }

    errors: [
        ConflictException
        ServiceQuotaExceededException
    ]
}

@readonly
@http(method: "GET", uri: "/gadgets/{gadgetId}")
operation GetGadget {
    input := {
        @required
        @httpLabel
        @protoIndex(1)
        gadgetId: ResourceId
    }

    output := {
        @required
        @protoIndex(1)
        gadget: Gadget
    }

    errors: [
        ResourceNotFoundException
    ]
}

@http(method: "PATCH", uri: "/gadgets/{gadgetId}")
operation UpdateGadget {
    input := {
        @required
        @httpLabel
        @protoIndex(1)
        gadgetId: ResourceId

        @protoIndex(2)
        description: String

        @protoIndex(3)
        tags: TagList

        @protoIndex(4)
        labels: TagMap

        @protoIndex(5)
        settings: CommonSettings

        @protoIndex(6)
        attributes: AttributeMap

        @protoIndex(7)
        capacity: Integer
    }

    output := {
        @required
        @protoIndex(1)
        gadget: Gadget
    }

    errors: [
        ResourceNotFoundException
        ConflictException
    ]
}

@idempotent
@http(method: "DELETE", uri: "/gadgets/{gadgetId}")
operation DeleteGadget {
    input := {
        @required
        @httpLabel
        @protoIndex(1)
        gadgetId: ResourceId
    }

    output := {}

    errors: [
        ResourceNotFoundException
        ConflictException
    ]
}

@http(method: "POST", uri: "/gadgets/search")
operation ListGadgets {
    input := {
        @protoIndex(1)
        filters: FilterList

        @httpQuery("maxResults")
        @protoIndex(2)
        maxResults: MaxResults

        @httpQuery("nextToken")
        @protoIndex(3)
        nextToken: NextToken
    }

    output := {
        @required
        @protoIndex(1)
        items: GadgetSummaryList

        @protoIndex(2)
        nextToken: NextToken
    }
}

structure Sprocket {
    @required
    @protoIndex(1)
    sprocketId: ResourceId

    @required
    @protoIndex(2)
    arn: Arn

    @required
    @protoIndex(3)
    name: ResourceName

    @required
    @protoIndex(4)
    status: ResourceStatus

    @protoIndex(5)
    description: String

    @protoIndex(6)
    createdAt: Timestamp

    @protoIndex(7)
    updatedAt: Timestamp

    @protoIndex(8)
    tags: TagList

    @protoIndex(9)
    labels: TagMap

    @protoIndex(10)
    settings: CommonSettings

    @protoIndex(11)
    attributes: AttributeMap

    @protoIndex(12)
    capacity: Integer

    @protoIndex(13)
    sizeBytes: Long
}

structure SprocketSummary {
    @required
    @protoIndex(1)
    sprocketId: ResourceId

    @required
    @protoIndex(2)
    arn: Arn

    @required
    @protoIndex(3)
    name: ResourceName

    @required
    @protoIndex(4)
    status: ResourceStatus

    @protoIndex(5)
    createdAt: Timestamp

    @protoIndex(6)
    tags: TagList
}

list SprocketSummaryList {
    member: SprocketSummary
}

@idempotent
@http(method: "PUT", uri: "/sprockets")
operation CreateSprocket {
    input := {
        @required
        @protoIndex(1)
        name: ResourceName

        @protoIndex(2)
        description: String

        @protoIndex(3)
        tags: TagList

        @protoIndex(4)
        labels: TagMap

        @protoIndex(5)
        settings: CommonSettings

        @protoIndex(6)
        attributes: AttributeMap

        @protoIndex(7)
        capacity: Integer

        @idempotencyToken
        @protoIndex(8)
        clientToken: ClientToken
    }

    output := {
        @required
        @protoIndex(1)
        sprocket: Sprocket
    }

    errors: [
        ConflictException
        ServiceQuotaExceededException
    ]
}

@readonly
@http(method: "GET", uri: "/sprockets/{sprocketId}")
operation GetSprocket {
    input := {
        @required
        @httpLabel
        @protoIndex(1)
        sprocketId: ResourceId
    }

    output := {
        @required
        @protoIndex(1)
        sprocket: Sprocket
    }

    errors: [
        ResourceNotFoundException
    ]
}

@http(method: "PATCH", uri: "/sprockets/{sprocketId}")
operation UpdateSprocket {
    input := {
        @required
        @httpLabel
        @protoIndex(1)
        sprocketId: ResourceId

        @protoIndex(2)
        description: String

        @protoIndex(3)
        tags: TagList

        @protoIndex(4)
        labels: TagMap

        @protoIndex(5)
        settings: CommonSettings

        @protoIndex(6)
        attributes: AttributeMap

        @protoIndex(7)
        capacity: Integer
    }

    output := {
        @required
        @protoIndex(1)
        sprocket: Sprocket
    }

    errors: [
        ResourceNotFoundException
        ConflictException
    ]
}

@idempotent
@http(method: "DELETE", uri: "/sprockets/{sprocketId}")
operation DeleteSprocket {
    input := {
        @required
        @httpLabel
        @protoIndex(1)
        sprocketId: ResourceId
    }

    output := {}

    errors: [
        ResourceNotFoundException
        ConflictException
    ]
}

@http(method: "POST", uri: "/sprockets/search")
operation ListSprockets {
    input := {
        @protoIndex(1)
        filters: FilterList

        @httpQuery("maxResults")
        @protoIndex(2)
        maxResults: MaxResults

        @httpQuery("nextToken")
        @protoIndex(3)
        nextToken: NextToken
    }

    output := {
        @required
        @protoIndex(1)
        items: SprocketSummaryList

        @protoIndex(2)
        nextToken: NextToken
    }
}

structure Bucket {
    @required
    @protoIndex(1)
    bucketId: ResourceId

    @required
    @protoIndex(2)
    arn: Arn

    @required
    @protoIndex(3)
    name: ResourceName

    @required
    @protoIndex(4)
    status: ResourceStatus

    @protoIndex(5)
    description: String

    @protoIndex(6)
    createdAt: Timestamp

    @protoIndex(7)
    updatedAt: Timestamp

    @protoIndex(8)
    tags: TagList

    @protoIndex(9)
    labels: TagMap

    @protoIndex(10)
    settings: CommonSettings

    @protoIndex(11)
    attributes: AttributeMap

    @protoIndex(12)
    capacity: Integer

    @protoIndex(13)
    sizeBytes: Long
}

structure BucketSummary {
    @required
    @protoIndex(1)
    bucketId: ResourceId

    @required
    @protoIndex(2)
    arn: Arn

    @required
    @protoIndex(3)
    name: ResourceName

    @required
    @protoIndex(4)
    status: ResourceStatus

    @protoIndex(5)
    createdAt: Timestamp

    @protoIndex(6)
    tags: TagList
}

list BucketSummaryList {
    member: BucketSummary
}

@idempotent
@http(method: "PUT", uri: "/buckets")
operation CreateBucket {
    input := {
        @required
        @protoIndex(1)
        name: ResourceName

        @protoIndex(2)
        description: String

        @protoIndex(3)
        tags: TagList

        @protoIndex(4)
        labels: TagMap

        @protoIndex(5)
        settings: CommonSettings

        @protoIndex(6)
        attributes: AttributeMap

        @protoIndex(7)
        capacity: Integer

        @idempotencyToken
        @protoIndex(8)
        clientToken: ClientToken
    }

    output := {
        @required
        @protoIndex(1)
        bucket: Bucket
    }

    errors: [
        ConflictException
        ServiceQuotaExceededException
    ]
}

@readonly
@http(method: "GET", uri: "/buckets/{bucketId}")
operation GetBucket {
    input := {
        @required
        @httpLabel
        @protoIndex(1)
        bucketId: ResourceId
    }

    output := {
        @required
        @protoIndex(1)
        bucket: Bucket
    }

    errors: [
        ResourceNotFoundException
    ]
}

@http(method: "PATCH", uri: "/buckets/{bucketId}")
operation UpdateBucket {
    input := {
        @required
        @httpLabel
        @protoIndex(1)
        bucketId: ResourceId

        @protoIndex(2)
        description: String

        @protoIndex(3)
        tags: TagList

        @protoIndex(4)
        labels: TagMap

        @protoIndex(5)
        settings: CommonSettings

        @protoIndex(6)
        attributes: AttributeMap

        @protoIndex(7)
        capacity: Integer
    }

    output := {
        @required
        @protoIndex(1)
        bucket: Bucket
    }

    errors: [
        ResourceNotFoundException
        ConflictException
    ]
}

@idempotent
@http(method: "DELETE", uri: "/buckets/{bucketId}")
operation DeleteBucket {
    input := {
        @required
        @httpLabel
        @protoIndex(1)
        bucketId: ResourceId
    }

    output := {}

    errors: [
        ResourceNotFoundException
        ConflictException
    ]
}

@http(method: "POST", uri: "/buckets/search")
operation ListBuckets {
    input := {
        @protoIndex(1)
        filters: FilterList

        @httpQuery("maxResults")
        @protoIndex(2)
        maxResults: MaxResults

        @httpQuery("nextToken")
        @protoIndex(3)
        nextToken: NextToken
    }

    output := {
        @required
        @protoIndex(1)
        items: BucketSummaryList

        @protoIndex(2)
        nextToken: NextToken
    }
}

structure Pipeline {
    @required
    @protoIndex(1)
    pipelineId: ResourceId

    @required
    @protoIndex(2)
    arn: Arn

    @required
    @protoIndex(3)
    name: ResourceName

    @required
    @protoIndex(4)
    status: ResourceStatus

    @protoIndex(5)
    description: String

    @protoIndex(6)
    createdAt: Timestamp

    @protoIndex(7)
    updatedAt: Timestamp

    @protoIndex(8)
    tags: TagList

    @protoIndex(9)
    labels: TagMap

    @protoIndex(10)
    settings: CommonSettings

    @protoIndex(11)
    attributes: AttributeMap

    @protoIndex(12)
    capacity: Integer

    @protoIndex(13)
    sizeBytes: Long
}

structure PipelineSummary {
    @required
    @protoIndex(1)
    pipelineId: ResourceId

    @required
    @protoIndex(2)
    arn: Arn

    @required
    @protoIndex(3)
    name: ResourceName

    @required
    @protoIndex(4)
    status: ResourceStatus

    @protoIndex(5)
    createdAt: Timestamp

    @protoIndex(6)
    tags: TagList
}

list PipelineSummaryList {
    member: PipelineSummary
}

@idempotent
@http(method: "PUT", uri: "/pipelines")
operation CreatePipeline {
    input := {
        @required
        @protoIndex(1)
        name: ResourceName

        @protoIndex(2)
        description: String

        @protoIndex(3)
        tags: TagList

        @protoIndex(4)
        labels: TagMap

        @protoIndex(5)
        settings: CommonSettings

        @protoIndex(6)
        attributes: AttributeMap

        @protoIndex(7)
        capacity: Integer

        @idempotencyToken
        @protoIndex(8)
        clientToken: ClientToken
    }

    output := {
        @required
        @protoIndex(1)
        pipeline: Pipeline
    }

    errors: [
        ConflictException
        ServiceQuotaExceededException
    ]
}

@readonly
@http(method: "GET", uri: "/pipelines/{pipelineId}")
operation GetPipeline {
    input := {
        @required
        @httpLabel
        @protoIndex(1)
        pipelineId: ResourceId
    }

    output := {
        @required
        @protoIndex(1)
        pipeline: Pipeline
    }

    errors: [
        ResourceNotFoundException
    ]
}

@http(method: "PATCH", uri: "/pipelines/{pipelineId}")
operation UpdatePipeline {
    input := {
        @required
        @httpLabel
        @protoIndex(1)
        pipelineId: ResourceId

        @protoIndex(2)
        description: String

        @protoIndex(3)
        tags: TagList

        @protoIndex(4)
        labels: TagMap

        @protoIndex(5)
        settings: CommonSettings

        @protoIndex(6)
        attributes: AttributeMap

        @protoIndex(7)
        capacity: Integer
    }

    output := {
        @required
        @protoIndex(1)
        pipeline: Pipeline
    }

    errors: [
        ResourceNotFoundException
        ConflictException
    ]
}

@idempotent
@http(method: "DELETE", uri: "/pipelines/{pipelineId}")
operation DeletePipeline {
    input := {
        @required
        @httpLabel
        @protoIndex(1)
        pipelineId: ResourceId
    }

    output := {}

    errors: [
        ResourceNotFoundException
        ConflictException
    ]
}

@http(method: "POST", uri: "/pipelines/search")
operation ListPipelines {
    input := {
        @protoIndex(1)
        filters: FilterList

        @httpQuery("maxResults")
        @protoIndex(2)
        maxResults: MaxResults

        @httpQuery("nextToken")
        @protoIndex(3)
        nextToken: NextToken
    }

    output := {
        @required
        @protoIndex(1)
        items: PipelineSummaryList

        @protoIndex(2)
        nextToken: NextToken
    }
}

structure Cluster {
    @required
    @protoIndex(1)
    clusterId: ResourceId

    @required
    @protoIndex(2)
    arn: Arn

    @required
    @protoIndex(3)
    name: ResourceName

    @required
    @protoIndex(4)
    status: ResourceStatus

    @protoIndex(5)
    description: String

    @protoIndex(6)
    createdAt: Timestamp

    @protoIndex(7)
    updatedAt: Timestamp

    @protoIndex(8)
    tags: TagList

    @protoIndex(9)
    labels: TagMap

    @protoIndex(10)
    settings: CommonSettings

    @protoIndex(11)
    attributes: AttributeMap

    @protoIndex(12)
    capacity: Integer

    @protoIndex(13)
    sizeBytes: Long
}

structure ClusterSummary {
    @required
    @protoIndex(1)
    clusterId: ResourceId

    @required
    @protoIndex(2)
    arn: Arn

    @required
    @protoIndex(3)
    name: ResourceName

    @required
    @protoIndex(4)
    status: ResourceStatus

    @protoIndex(5)
    createdAt: Timestamp

    @protoIndex(6)
    tags: TagList
}

list ClusterSummaryList {
    member: ClusterSummary
}

@idempotent
@http(method: "PUT", uri: "/clusters")
operation CreateCluster {
    input := {
        @required
        @protoIndex(1)
        name: ResourceName

        @protoIndex(2)
        description: String

        @protoIndex(3)
        tags: TagList

        @protoIndex(4)
        labels: TagMap

        @protoIndex(5)
        settings: CommonSettings

        @protoIndex(6)
        attributes: AttributeMap

        @protoIndex(7)
        capacity: Integer

        @idempotencyToken
        @protoIndex(8)
        clientToken: ClientToken
    }

    output := {
        @required
        @protoIndex(1)
        cluster: Cluster
    }

    errors: [
        ConflictException
        ServiceQuotaExceededException
    ]
}

@readonly
@http(method: "GET", uri: "/clusters/{clusterId}")
operation GetCluster {
    input := {
        @required
        @httpLabel
        @protoIndex(1)
        clusterId: ResourceId
    }

    output := {
        @required
        @protoIndex(1)
        cluster: Cluster
    }

    errors: [
        ResourceNotFoundException
    ]
}

@http(method: "PATCH", uri: "/clusters/{clusterId}")
operation UpdateCluster {
    input := {
        @required
        @httpLabel
        @protoIndex(1)
        clusterId: ResourceId

        @protoIndex(2)
        description: String

        @protoIndex(3)
        tags: TagList

        @protoIndex(4)
        labels: TagMap

        @protoIndex(5)
        settings: CommonSettings

        @protoIndex(6)
        attributes: AttributeMap

        @protoIndex(7)
        capacity: Integer
    }

    output := {
        @required
        @protoIndex(1)
        cluster: Cluster
    }

    errors: [
        ResourceNotFoundException
        ConflictException
    ]
}

@idempotent
@http(method: "DELETE", uri: "/clusters/{clusterId}")
operation DeleteCluster {
    input := {
        @required
        @httpLabel
        @protoIndex(1)
        clusterId: ResourceId
    }

    output := {}

    errors: [
        ResourceNotFoundException
        ConflictException
    ]
}

@http(method: "POST", uri: "/clusters/search")
operation ListClusters {
    input := {
        @protoIndex(1)
        filters: FilterList

        @httpQuery("maxResults")
        @protoIndex(2)
        maxResults: MaxResults

        @httpQuery("nextToken")
        @protoIndex(3)
        nextToken: NextToken
    }

    output := {
        @required
        @protoIndex(1)
        items: ClusterSummaryList

        @protoIndex(2)
        nextToken: NextToken
    }
}

structure Volume {
    @required
    @protoIndex(1)
    volumeId: ResourceId

    @required
    @protoIndex(2)
    arn: Arn

    @required
    @protoIndex(3)
    name: ResourceName

    @required
    @protoIndex(4)
    status: ResourceStatus

    @protoIndex(5)
    description: String

    @protoIndex(6)
    createdAt: Timestamp

    @protoIndex(7)
    updatedAt: Timestamp

    @protoIndex(8)
    tags: TagList

    @protoIndex(9)
    labels: TagMap

    @protoIndex(10)
    settings: CommonSettings

    @protoIndex(11)
    attributes: AttributeMap

    @protoIndex(12)
    capacity: Integer

    @protoIndex(13)
    sizeBytes: Long
}

structure VolumeSummary {
    @required
    @protoIndex(1)
    volumeId: ResourceId

    @required
    @protoIndex(2)
    arn: Arn

    @required
    @protoIndex(3)
    name: ResourceName

    @required
    @protoIndex(4)
    status: ResourceStatus

    @protoIndex(5)
    createdAt: Timestamp

    @protoIndex(6)
    tags: TagList
}

list VolumeSummaryList {
    member: VolumeSummary
}

@idempotent
@http(method: "PUT", uri: "/volumes")
operation CreateVolume {
    input := {
        @required
        @protoIndex(1)
        name: ResourceName

        @protoIndex(2)
        description: String

        @protoIndex(3)
        tags: TagList

        @protoIndex(4)
        labels: TagMap

        @protoIndex(5)
        settings: CommonSettings

        @protoIndex(6)
        attributes: AttributeMap

        @protoIndex(7)
        capacity: Integer

        @idempotencyToken
        @protoIndex(8)
        clientToken: ClientToken
    }

    output := {
        @required
        @protoIndex(1)
        volume: Volume
    }

    errors: [
        ConflictException
        ServiceQuotaExceededException
    ]
}

@readonly
@http(method: "GET", uri: "/volumes/{volumeId}")
operation GetVolume {
    input := {
        @required
        @httpLabel
        @protoIndex(1)
        volumeId: ResourceId
    }

    output := {
        @required
        @protoIndex(1)
        volume: Volume
    }

    errors: [
        ResourceNotFoundException
    ]
}

@http(method: "PATCH", uri: "/volumes/{volumeId}")
operation UpdateVolume {
    input := {
        @required
        @httpLabel
        @protoIndex(1)
        volumeId: ResourceId

        @protoIndex(2)
        description: String

        @protoIndex(3)
        tags: TagList

        @protoIndex(4)
        labels: TagMap

        @protoIndex(5)
        settings: CommonSettings

        @protoIndex(6)
        attributes: AttributeMap

        @protoIndex(7)
        capacity: Integer
    }

    output := {
        @required
        @protoIndex(1)
        volume: Volume
    }

    errors: [
        ResourceNotFoundException
        ConflictException
    ]
}

@idempotent
@http(method: "DELETE", uri: "/volumes/{volumeId}")
operation DeleteVolume {
    input := {
        @required
        @httpLabel
        @protoIndex(1)
        volumeId: ResourceId
    }

    output := {}

    errors: [
        ResourceNotFoundException
        ConflictException
    ]
}

@http(method: "POST", uri: "/volumes/search")
operation ListVolumes {
    input := {
        @protoIndex(1)
        filters: FilterList

        @httpQuery("maxResults")
        @protoIndex(2)
        maxResults: MaxResults

        @httpQuery("nextToken")
        @protoIndex(3)
        nextToken: NextToken
    }

    output := {
        @required
        @protoIndex(1)
        items: VolumeSummaryList

        @protoIndex(2)
        nextToken: NextToken
    }
}

structure Snapshot {
    @required
    @protoIndex(1)
    snapshotId: ResourceId

    @required
    @protoIndex(2)
    arn: Arn

    @required
    @protoIndex(3)
    name: ResourceName

    @required
    @protoIndex(4)
    status: ResourceStatus

    @protoIndex(5)
    description: String

    @protoIndex(6)
    createdAt: Timestamp

    @protoIndex(7)
    updatedAt: Timestamp

    @protoIndex(8)
    tags: TagList

    @protoIndex(9)
    labels: TagMap

    @protoIndex(10)
    settings: CommonSettings

    @protoIndex(11)
    attributes: AttributeMap

    @protoIndex(12)
    capacity: Integer

    @protoIndex(13)
    sizeBytes: Long
}

structure SnapshotSummary {
    @required
    @protoIndex(1)
    snapshotId: ResourceId

    @required
    @protoIndex(2)
    arn: Arn

    @required
    @protoIndex(3)
    name: ResourceName

    @required
    @protoIndex(4)
    status: ResourceStatus

    @protoIndex(5)
    createdAt: Timestamp

    @protoIndex(6)
    tags: TagList
}

list SnapshotSummaryList {
    member: SnapshotSummary
}

@idempotent
@http(method: "PUT", uri: "/snapshots")
operation CreateSnapshot {
    input := {
        @required
        @protoIndex(1)
        name: ResourceName

        @protoIndex(2)
        description: String

        @protoIndex(3)
        tags: TagList

        @protoIndex(4)
        labels: TagMap

        @protoIndex(5)
        settings: CommonSettings

        @protoIndex(6)
        attributes: AttributeMap

        @protoIndex(7)
        capacity: Integer

        @idempotencyToken
        @protoIndex(8)
        clientToken: ClientToken
    }

    output := {
        @required
        @protoIndex(1)
        snapshot: Snapshot
    }

    errors: [
        ConflictException
        ServiceQuotaExceededException
    ]
}

@readonly
@http(method: "GET", uri: "/snapshots/{snapshotId}")
operation GetSnapshot {
    input := {
        @required
        @httpLabel
        @protoIndex(1)
        snapshotId: ResourceId
    }

    output := {
        @required
        @protoIndex(1)
        snapshot: Snapshot
    }

    errors: [
        ResourceNotFoundException
    ]
}

@http(method: "PATCH", uri: "/snapshots/{snapshotId}")
operation UpdateSnapshot {
    input := {
        @required
        @httpLabel
        @protoIndex(1)
        snapshotId: ResourceId

        @protoIndex(2)
        description: String

        @protoIndex(3)
        tags: TagList

        @protoIndex(4)
        labels: TagMap

        @protoIndex(5)
        settings: CommonSettings

        @protoIndex(6)
        attributes: AttributeMap

        @protoIndex(7)
        capacity: Integer
    }

    output := {
        @required
        @protoIndex(1)
        snapshot: Snapshot
    }

    errors: [
        ResourceNotFoundException
        ConflictException
    ]
}

@idempotent
@http(method: "DELETE", uri: "/snapshots/{snapshotId}")
operation DeleteSnapshot {
    input := {
        @required
        @httpLabel
        @protoIndex(1)
        snapshotId: ResourceId
    }

    output := {}

    errors: [
        ResourceNotFoundException
        ConflictException
    ]
}

@http(method: "POST", uri: "/snapshots/search")
operation ListSnapshots {
    input := {
        @protoIndex(1)
        filters: FilterList

        @httpQuery("maxResults")
        @protoIndex(2)
        maxResults: MaxResults

        @httpQuery("nextToken")
        @protoIndex(3)
        nextToken: NextToken
    }

    output := {
        @required
        @protoIndex(1)
        items: SnapshotSummaryList

        @protoIndex(2)
        nextToken: NextToken
    }
}

structure Function {
    @required
    @protoIndex(1)
    functionId: ResourceId

    @required
    @protoIndex(2)
    arn: Arn

    @required
    @protoIndex(3)
    name: ResourceName

    @required
    @protoIndex(4)
    status: ResourceStatus

    @protoIndex(5)
    description: String

    @protoIndex(6)
    createdAt: Timestamp

    @protoIndex(7)
    updatedAt: Timestamp

    @protoIndex(8)
    tags: TagList

    @protoIndex(9)
    labels: TagMap

    @protoIndex(10)
    settings: CommonSettings

    @protoIndex(11)
    attributes: AttributeMap

    @protoIndex(12)
    capacity: Integer

    @protoIndex(13)
    sizeBytes: Long
}

structure FunctionSummary {
    @required
    @protoIndex(1)
    functionId: ResourceId

    @required
    @protoIndex(2)
    arn: Arn

    @required
    @protoIndex(3)
    name: ResourceName

    @required
    @protoIndex(4)
    status: ResourceStatus

    @protoIndex(5)
    createdAt: Timestamp

    @protoIndex(6)
    tags: TagList
}

list FunctionSummaryList {
    member: FunctionSummary
}

@idempotent
@http(method: "PUT", uri: "/functions")
operation CreateFunction {
    input := {
        @required
        @protoIndex(1)
        name: ResourceName

        @protoIndex(2)
        description: String

        @protoIndex(3)
        tags: TagList

        @protoIndex(4)
        labels: TagMap

        @protoIndex(5)
        settings: CommonSettings

        @protoIndex(6)
        attributes: AttributeMap

        @protoIndex(7)
        capacity: Integer

        @idempotencyToken
        @protoIndex(8)
        clientToken: ClientToken
    }

    output := {
        @required
        @protoIndex(1)
        function: Function
    }

    errors: [
        ConflictException
        ServiceQuotaExceededException
    ]
}

@readonly
@http(method: "GET", uri: "/functions/{functionId}")
operation GetFunction {
    input := {
        @required
        @httpLabel
        @protoIndex(1)
        functionId: ResourceId
    }

    output := {
        @required
        @protoIndex(1)
        function: Function
    }

    errors: [
        ResourceNotFoundException
    ]
}

@http(method: "PATCH", uri: "/functions/{functionId}")
operation UpdateFunction {
    input := {
        @required
        @httpLabel
        @protoIndex(1)
        functionId: ResourceId

        @protoIndex(2)
        description: String

        @protoIndex(3)
        tags: TagList

        @protoIndex(4)
        labels: TagMap

        @protoIndex(5)
        settings: CommonSettings

        @protoIndex(6)
        attributes: AttributeMap

        @protoIndex(7)
        capacity: Integer
    }

    output := {
        @required
        @protoIndex(1)
        function: Function
    }

    errors: [
        ResourceNotFoundException
        ConflictException
    ]
}

@idempotent
@http(method: "DELETE", uri: "/functions/{functionId}")
operation DeleteFunction {
    input := {
        @required
        @httpLabel
        @protoIndex(1)
        functionId: ResourceId
    }

    output := {}

    errors: [
        ResourceNotFoundException
        ConflictException
    ]
}

@http(method: "POST", uri: "/functions/search")
operation ListFunctions {
    input := {
        @protoIndex(1)
        filters: FilterList

        @httpQuery("maxResults")
        @protoIndex(2)
        maxResults: MaxResults

        @httpQuery("nextToken")
        @protoIndex(3)
        nextToken: NextToken
    }

    output := {
        @required
        @protoIndex(1)
        items: FunctionSummaryList

        @protoIndex(2)
        nextToken: NextToken
    }
}

structure Queue {
    @required
    @protoIndex(1)
    queueId: ResourceId

    @required
    @protoIndex(2)
    arn: Arn

    @required
    @protoIndex(3)
    name: ResourceName

    @required
    @protoIndex(4)
    status: ResourceStatus

    @protoIndex(5)
    description: String

    @protoIndex(6)
    createdAt: Timestamp

    @protoIndex(7)
    updatedAt: Timestamp

    @protoIndex(8)
    tags: TagList

    @protoIndex(9)
    labels: TagMap

    @protoIndex(10)
    settings: CommonSettings

    @protoIndex(11)
    attributes: AttributeMap

    @protoIndex(12)
    capacity: Integer

    @protoIndex(13)
    sizeBytes: Long
}

structure QueueSummary {
    @required
    @protoIndex(1)
    queueId: ResourceId

    @required
    @protoIndex(2)
    arn: Arn

    @required
    @protoIndex(3)
    name: ResourceName

    @required
    @protoIndex(4)
    status: ResourceStatus

    @protoIndex(5)
    createdAt: Timestamp

    @protoIndex(6)
    tags: TagList
}

list QueueSummaryList {
    member: QueueSummary
}

@idempotent
@http(method: "PUT", uri: "/queues")
operation CreateQueue {
    input := {
        @required
        @protoIndex(1)
        name: ResourceName

        @protoIndex(2)
        description: String

        @protoIndex(3)
        tags: TagList

        @protoIndex(4)
        labels: TagMap

        @protoIndex(5)
        settings: CommonSettings

        @protoIndex(6)
        attributes: AttributeMap

        @protoIndex(7)
        capacity: Integer

        @idempotencyToken
        @protoIndex(8)
        clientToken: ClientToken
    }

    output := {
        @required
        @protoIndex(1)
        queue: Queue
    }

    errors: [
        ConflictException
        ServiceQuotaExceededException
    ]
}

@readonly
@http(method: "GET", uri: "/queues/{queueId}")
operation GetQueue {
    input := {
        @required
        @httpLabel
        @protoIndex(1)
        queueId: ResourceId
    }

    output := {
        @required
        @protoIndex(1)
        queue: Queue
    }

    errors: [
        ResourceNotFoundException
    ]
}

@http(method: "PATCH", uri: "/queues/{queueId}")
operation UpdateQueue {
    input := {
        @required
        @httpLabel
        @protoIndex(1)
        queueId: ResourceId

        @protoIndex(2)
        description: String

        @protoIndex(3)
        tags: TagList

        @protoIndex(4)
        labels: TagMap

        @protoIndex(5)
        settings: CommonSettings

        @protoIndex(6)
        attributes: AttributeMap

        @protoIndex(7)
        capacity: Integer
    }

    output := {
        @required
        @protoIndex(1)
        queue: Queue
    }

    errors: [
        ResourceNotFoundException
        ConflictException
    ]
}

@idempotent
@http(method: "DELETE", uri: "/queues/{queueId}")
operation DeleteQueue {
    input := {
        @required
        @httpLabel
        @protoIndex(1)
        queueId: ResourceId
    }

    output := {}

    errors: [
        ResourceNotFoundException
        ConflictException
    ]
}

@http(method: "POST", uri: "/queues/search")
operation ListQueues {
    input := {
        @protoIndex(1)
        filters: FilterList

        @httpQuery("maxResults")
        @protoIndex(2)
        maxResults: MaxResults

        @httpQuery("nextToken")
        @protoIndex(3)
        nextToken: NextToken
    }

    output := {
        @required
        @protoIndex(1)
        items: QueueSummaryList

        @protoIndex(2)
        nextToken: NextToken
    }
}

structure Topic {
    @required
    @protoIndex(1)
    topicId: ResourceId

    @required
    @protoIndex(2)
    arn: Arn

    @required
    @protoIndex(3)
    name: ResourceName

    @required
    @protoIndex(4)
    status: ResourceStatus

    @protoIndex(5)
    description: String

    @protoIndex(6)
    createdAt: Timestamp

    @protoIndex(7)
    updatedAt: Timestamp

    @protoIndex(8)
    tags: TagList

    @protoIndex(9)
    labels: TagMap

    @protoIndex(10)
    settings: CommonSettings

    @protoIndex(11)
    attributes: AttributeMap

    @protoIndex(12)
    capacity: Integer

    @protoIndex(13)
    sizeBytes: Long
}

structure TopicSummary {
    @required
    @protoIndex(1)
    topicId: ResourceId

    @required
    @protoIndex(2)
    arn: Arn

    @required
    @protoIndex(3)
    name: ResourceName

    @required
    @protoIndex(4)
    status: ResourceStatus

    @protoIndex(5)
    createdAt: Timestamp

    @protoIndex(6)
    tags: TagList
}

list TopicSummaryList {
    member: TopicSummary
}

@idempotent
@http(method: "PUT", uri: "/topics")
operation CreateTopic {
    input := {
        @required
        @protoIndex(1)
        name: ResourceName

        @protoIndex(2)
        description: String

        @protoIndex(3)
        tags: TagList

        @protoIndex(4)
        labels: TagMap

        @protoIndex(5)
        settings: CommonSettings

        @protoIndex(6)
        attributes: AttributeMap

        @protoIndex(7)
        capacity: Integer

        @idempotencyToken
        @protoIndex(8)
        clientToken: ClientToken
    }

    output := {
        @required
        @protoIndex(1)
        topic: Topic
    }

    errors: [
        ConflictException
        ServiceQuotaExceededException
    ]
}

@readonly
@http(method: "GET", uri: "/topics/{topicId}")
operation GetTopic {
    input := {
        @required
        @httpLabel
        @protoIndex(1)
        topicId: ResourceId
    }

    output := {
        @required
        @protoIndex(1)
        topic: Topic
    }

    errors: [
        ResourceNotFoundException
    ]
}

@http(method: "PATCH", uri: "/topics/{topicId}")
operation UpdateTopic {
    input := {
        @required
        @httpLabel
        @protoIndex(1)
        topicId: ResourceId

        @protoIndex(2)
        description: String

        @protoIndex(3)
        tags: TagList

        @protoIndex(4)
        labels: TagMap

        @protoIndex(5)
        settings: CommonSettings

        @protoIndex(6)
        attributes: AttributeMap

        @protoIndex(7)
        capacity: Integer
    }

    output := {
        @required
        @protoIndex(1)
        topic: Topic
    }

    errors: [
        ResourceNotFoundException
        ConflictException
    ]
}

@idempotent
@http(method: "DELETE", uri: "/topics/{topicId}")
operation DeleteTopic {
    input := {
        @required
        @httpLabel
        @protoIndex(1)
        topicId: ResourceId
    }

    output := {}

    errors: [
        ResourceNotFoundException
        ConflictException
    ]
}

@http(method: "POST", uri: "/topics/search")
operation ListTopics {
    input := {
        @protoIndex(1)
        filters: FilterList

        @httpQuery("maxResults")
        @protoIndex(2)
        maxResults: MaxResults

        @httpQuery("nextToken")
        @protoIndex(3)
        nextToken: NextToken
    }

    output := {
        @required
        @protoIndex(1)
        items: TopicSummaryList

        @protoIndex(2)
        nextToken: NextToken
    }
}

structure Stream {
    @required
    @protoIndex(1)
    streamId: ResourceId

    @required
    @protoIndex(2)
    arn: Arn

    @required
    @protoIndex(3)
    name: ResourceName

    @required
    @protoIndex(4)
    status: ResourceStatus

    @protoIndex(5)
    description: String

    @protoIndex(6)
    createdAt: Timestamp

    @protoIndex(7)
    updatedAt: Timestamp

    @protoIndex(8)
    tags: TagList

    @protoIndex(9)
    labels: TagMap

    @protoIndex(10)
    settings: CommonSettings

    @protoIndex(11)
    attributes: AttributeMap

    @protoIndex(12)
    capacity: Integer

    @protoIndex(13)
    sizeBytes: Long
}

structure StreamSummary {
    @required
    @protoIndex(1)
    streamId: ResourceId

    @required
    @protoIndex(2)
    arn: Arn

    @required
    @protoIndex(3)
    name: ResourceName

    @required
    @protoIndex(4)
    status: ResourceStatus

    @protoIndex(5)
    createdAt: Timestamp

    @protoIndex(6)
    tags: TagList
}

list StreamSummaryList {
    member: StreamSummary
}

@idempotent
@http(method: "PUT", uri: "/streams")
operation CreateStream {
    input := {
        @required
        @protoIndex(1)
        name: ResourceName

        @protoIndex(2)
        description: String

        @protoIndex(3)
        tags: TagList

        @protoIndex(4)
        labels: TagMap

        @protoIndex(5)
        settings: CommonSettings

        @protoIndex(6)
        attributes: AttributeMap

        @protoIndex(7)
        capacity: Integer

        @idempotencyToken
        @protoIndex(8)
        clientToken: ClientToken
    }

    output := {
        @required
        @protoIndex(1)
        stream: Stream
    }

    errors: [
        ConflictException
        ServiceQuotaExceededException
    ]
}

@readonly
@http(method: "GET", uri: "/streams/{streamId}")
operation GetStream {
    input := {
        @required
        @httpLabel
        @protoIndex(1)
        streamId: ResourceId
    }

    output := {
        @required
        @protoIndex(1)
        stream: Stream
    }

    errors: [
        ResourceNotFoundException
    ]
}

@http(method: "PATCH", uri: "/streams/{streamId}")
operation UpdateStream {
    input := {
        @required
        @httpLabel
        @protoIndex(1)
        streamId: ResourceId

        @protoIndex(2)
        description: String

        @protoIndex(3)
        tags: TagList

        @protoIndex(4)
        labels: TagMap

        @protoIndex(5)
        settings: CommonSettings

        @protoIndex(6)
        attributes: AttributeMap

        @protoIndex(7)
        capacity: Integer
    }

    output := {
        @required
        @protoIndex(1)
        stream: Stream
    }

    errors: [
        ResourceNotFoundException
        ConflictException
    ]
}

@idempotent
@http(method: "DELETE", uri: "/streams/{streamId}")
operation DeleteStream {
    input := {
        @required
        @httpLabel
        @protoIndex(1)
        streamId: ResourceId
    }

    output := {}

    errors: [
        ResourceNotFoundException
        ConflictException
    ]
}

@http(method: "POST", uri: "/streams/search")
operation ListStreams {
    input := {
        @protoIndex(1)
        filters: FilterList

        @httpQuery("maxResults")
        @protoIndex(2)
        maxResults: MaxResults

        @httpQuery("nextToken")
        @protoIndex(3)
        nextToken: NextToken
    }

    output := {
        @required
        @protoIndex(1)
        items: StreamSummaryList

        @protoIndex(2)
        nextToken: NextToken
    }
}
