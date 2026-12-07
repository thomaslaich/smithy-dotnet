$version: "2"

// Synthetic, AWS-sized service for the construction benchmark: 12 resources with
// five operations each, all sharing tags, a recursive attribute value, filters,
// and the service's errors, as real AWS models do. Only binding the client or
// server is measured; no request is sent.
namespace nsmithy.bench.large

use alloy.proto#grpc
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
    message: String
}

@error("client")
@httpError(429)
@retryable(throttling: true)
structure ThrottlingException {
    message: String
    retryAfterSeconds: Integer
}

@error("server")
@httpError(500)
structure InternalServerException {
    message: String
    requestId: String
}

@error("client")
@httpError(404)
structure ResourceNotFoundException {
    message: String
    resourceId: String
    resourceType: String
}

@error("client")
@httpError(409)
structure ConflictException {
    message: String
    resourceId: String
}

@error("client")
@httpError(402)
structure ServiceQuotaExceededException {
    message: String
    quotaCode: String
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
    key: String

    @required
    @length(max: 256)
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
    s: String
    n: String
    b: Blob
    bool: Boolean

    @protoWrapped
    ss: StringList

    @protoWrapped
    l: AttributeValueList

    @protoWrapped
    m: AttributeMap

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
    name: String

    @required
    values: StringList
}

list FilterList {
    member: Filter
}

structure EncryptionSettings {
    enabled: Boolean
    kmsKeyId: Arn
    algorithm: String
}

structure NetworkSettings {
    subnetIds: StringList
    securityGroupIds: StringList
    publicAccess: Boolean
}

structure LoggingSettings {
    enabled: Boolean
    destination: Arn
    level: String
    retentionDays: Integer
}

structure CommonSettings {
    encryption: EncryptionSettings
    network: NetworkSettings
    logging: LoggingSettings
    attributes: AttributeMap
}


structure Widget {
    @required
    widgetId: ResourceId

    @required
    arn: Arn

    @required
    name: ResourceName

    @required
    status: ResourceStatus

    description: String
    createdAt: Timestamp
    updatedAt: Timestamp
    tags: TagList
    labels: TagMap
    settings: CommonSettings
    attributes: AttributeMap
    capacity: Integer
    sizeBytes: Long
}

structure WidgetSummary {
    @required
    widgetId: ResourceId

    @required
    arn: Arn

    @required
    name: ResourceName

    @required
    status: ResourceStatus

    createdAt: Timestamp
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
        name: ResourceName

        description: String
        tags: TagList
        labels: TagMap
        settings: CommonSettings
        attributes: AttributeMap
        capacity: Integer

        @idempotencyToken
        clientToken: ClientToken
    }

    output := {
        @required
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
        widgetId: ResourceId
    }

    output := {
        @required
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
        widgetId: ResourceId

        description: String
        tags: TagList
        labels: TagMap
        settings: CommonSettings
        attributes: AttributeMap
        capacity: Integer
    }

    output := {
        @required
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
        filters: FilterList

        @httpQuery("maxResults")
        maxResults: MaxResults

        @httpQuery("nextToken")
        nextToken: NextToken
    }

    output := {
        @required
        items: WidgetSummaryList

        nextToken: NextToken
    }
}

structure Gadget {
    @required
    gadgetId: ResourceId

    @required
    arn: Arn

    @required
    name: ResourceName

    @required
    status: ResourceStatus

    description: String
    createdAt: Timestamp
    updatedAt: Timestamp
    tags: TagList
    labels: TagMap
    settings: CommonSettings
    attributes: AttributeMap
    capacity: Integer
    sizeBytes: Long
}

structure GadgetSummary {
    @required
    gadgetId: ResourceId

    @required
    arn: Arn

    @required
    name: ResourceName

    @required
    status: ResourceStatus

    createdAt: Timestamp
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
        name: ResourceName

        description: String
        tags: TagList
        labels: TagMap
        settings: CommonSettings
        attributes: AttributeMap
        capacity: Integer

        @idempotencyToken
        clientToken: ClientToken
    }

    output := {
        @required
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
        gadgetId: ResourceId
    }

    output := {
        @required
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
        gadgetId: ResourceId

        description: String
        tags: TagList
        labels: TagMap
        settings: CommonSettings
        attributes: AttributeMap
        capacity: Integer
    }

    output := {
        @required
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
        filters: FilterList

        @httpQuery("maxResults")
        maxResults: MaxResults

        @httpQuery("nextToken")
        nextToken: NextToken
    }

    output := {
        @required
        items: GadgetSummaryList

        nextToken: NextToken
    }
}

structure Sprocket {
    @required
    sprocketId: ResourceId

    @required
    arn: Arn

    @required
    name: ResourceName

    @required
    status: ResourceStatus

    description: String
    createdAt: Timestamp
    updatedAt: Timestamp
    tags: TagList
    labels: TagMap
    settings: CommonSettings
    attributes: AttributeMap
    capacity: Integer
    sizeBytes: Long
}

structure SprocketSummary {
    @required
    sprocketId: ResourceId

    @required
    arn: Arn

    @required
    name: ResourceName

    @required
    status: ResourceStatus

    createdAt: Timestamp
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
        name: ResourceName

        description: String
        tags: TagList
        labels: TagMap
        settings: CommonSettings
        attributes: AttributeMap
        capacity: Integer

        @idempotencyToken
        clientToken: ClientToken
    }

    output := {
        @required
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
        sprocketId: ResourceId
    }

    output := {
        @required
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
        sprocketId: ResourceId

        description: String
        tags: TagList
        labels: TagMap
        settings: CommonSettings
        attributes: AttributeMap
        capacity: Integer
    }

    output := {
        @required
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
        filters: FilterList

        @httpQuery("maxResults")
        maxResults: MaxResults

        @httpQuery("nextToken")
        nextToken: NextToken
    }

    output := {
        @required
        items: SprocketSummaryList

        nextToken: NextToken
    }
}

structure Bucket {
    @required
    bucketId: ResourceId

    @required
    arn: Arn

    @required
    name: ResourceName

    @required
    status: ResourceStatus

    description: String
    createdAt: Timestamp
    updatedAt: Timestamp
    tags: TagList
    labels: TagMap
    settings: CommonSettings
    attributes: AttributeMap
    capacity: Integer
    sizeBytes: Long
}

structure BucketSummary {
    @required
    bucketId: ResourceId

    @required
    arn: Arn

    @required
    name: ResourceName

    @required
    status: ResourceStatus

    createdAt: Timestamp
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
        name: ResourceName

        description: String
        tags: TagList
        labels: TagMap
        settings: CommonSettings
        attributes: AttributeMap
        capacity: Integer

        @idempotencyToken
        clientToken: ClientToken
    }

    output := {
        @required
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
        bucketId: ResourceId
    }

    output := {
        @required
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
        bucketId: ResourceId

        description: String
        tags: TagList
        labels: TagMap
        settings: CommonSettings
        attributes: AttributeMap
        capacity: Integer
    }

    output := {
        @required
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
        filters: FilterList

        @httpQuery("maxResults")
        maxResults: MaxResults

        @httpQuery("nextToken")
        nextToken: NextToken
    }

    output := {
        @required
        items: BucketSummaryList

        nextToken: NextToken
    }
}

structure Pipeline {
    @required
    pipelineId: ResourceId

    @required
    arn: Arn

    @required
    name: ResourceName

    @required
    status: ResourceStatus

    description: String
    createdAt: Timestamp
    updatedAt: Timestamp
    tags: TagList
    labels: TagMap
    settings: CommonSettings
    attributes: AttributeMap
    capacity: Integer
    sizeBytes: Long
}

structure PipelineSummary {
    @required
    pipelineId: ResourceId

    @required
    arn: Arn

    @required
    name: ResourceName

    @required
    status: ResourceStatus

    createdAt: Timestamp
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
        name: ResourceName

        description: String
        tags: TagList
        labels: TagMap
        settings: CommonSettings
        attributes: AttributeMap
        capacity: Integer

        @idempotencyToken
        clientToken: ClientToken
    }

    output := {
        @required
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
        pipelineId: ResourceId
    }

    output := {
        @required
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
        pipelineId: ResourceId

        description: String
        tags: TagList
        labels: TagMap
        settings: CommonSettings
        attributes: AttributeMap
        capacity: Integer
    }

    output := {
        @required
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
        filters: FilterList

        @httpQuery("maxResults")
        maxResults: MaxResults

        @httpQuery("nextToken")
        nextToken: NextToken
    }

    output := {
        @required
        items: PipelineSummaryList

        nextToken: NextToken
    }
}

structure Cluster {
    @required
    clusterId: ResourceId

    @required
    arn: Arn

    @required
    name: ResourceName

    @required
    status: ResourceStatus

    description: String
    createdAt: Timestamp
    updatedAt: Timestamp
    tags: TagList
    labels: TagMap
    settings: CommonSettings
    attributes: AttributeMap
    capacity: Integer
    sizeBytes: Long
}

structure ClusterSummary {
    @required
    clusterId: ResourceId

    @required
    arn: Arn

    @required
    name: ResourceName

    @required
    status: ResourceStatus

    createdAt: Timestamp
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
        name: ResourceName

        description: String
        tags: TagList
        labels: TagMap
        settings: CommonSettings
        attributes: AttributeMap
        capacity: Integer

        @idempotencyToken
        clientToken: ClientToken
    }

    output := {
        @required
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
        clusterId: ResourceId
    }

    output := {
        @required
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
        clusterId: ResourceId

        description: String
        tags: TagList
        labels: TagMap
        settings: CommonSettings
        attributes: AttributeMap
        capacity: Integer
    }

    output := {
        @required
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
        filters: FilterList

        @httpQuery("maxResults")
        maxResults: MaxResults

        @httpQuery("nextToken")
        nextToken: NextToken
    }

    output := {
        @required
        items: ClusterSummaryList

        nextToken: NextToken
    }
}

structure Volume {
    @required
    volumeId: ResourceId

    @required
    arn: Arn

    @required
    name: ResourceName

    @required
    status: ResourceStatus

    description: String
    createdAt: Timestamp
    updatedAt: Timestamp
    tags: TagList
    labels: TagMap
    settings: CommonSettings
    attributes: AttributeMap
    capacity: Integer
    sizeBytes: Long
}

structure VolumeSummary {
    @required
    volumeId: ResourceId

    @required
    arn: Arn

    @required
    name: ResourceName

    @required
    status: ResourceStatus

    createdAt: Timestamp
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
        name: ResourceName

        description: String
        tags: TagList
        labels: TagMap
        settings: CommonSettings
        attributes: AttributeMap
        capacity: Integer

        @idempotencyToken
        clientToken: ClientToken
    }

    output := {
        @required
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
        volumeId: ResourceId
    }

    output := {
        @required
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
        volumeId: ResourceId

        description: String
        tags: TagList
        labels: TagMap
        settings: CommonSettings
        attributes: AttributeMap
        capacity: Integer
    }

    output := {
        @required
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
        filters: FilterList

        @httpQuery("maxResults")
        maxResults: MaxResults

        @httpQuery("nextToken")
        nextToken: NextToken
    }

    output := {
        @required
        items: VolumeSummaryList

        nextToken: NextToken
    }
}

structure Snapshot {
    @required
    snapshotId: ResourceId

    @required
    arn: Arn

    @required
    name: ResourceName

    @required
    status: ResourceStatus

    description: String
    createdAt: Timestamp
    updatedAt: Timestamp
    tags: TagList
    labels: TagMap
    settings: CommonSettings
    attributes: AttributeMap
    capacity: Integer
    sizeBytes: Long
}

structure SnapshotSummary {
    @required
    snapshotId: ResourceId

    @required
    arn: Arn

    @required
    name: ResourceName

    @required
    status: ResourceStatus

    createdAt: Timestamp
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
        name: ResourceName

        description: String
        tags: TagList
        labels: TagMap
        settings: CommonSettings
        attributes: AttributeMap
        capacity: Integer

        @idempotencyToken
        clientToken: ClientToken
    }

    output := {
        @required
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
        snapshotId: ResourceId
    }

    output := {
        @required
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
        snapshotId: ResourceId

        description: String
        tags: TagList
        labels: TagMap
        settings: CommonSettings
        attributes: AttributeMap
        capacity: Integer
    }

    output := {
        @required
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
        filters: FilterList

        @httpQuery("maxResults")
        maxResults: MaxResults

        @httpQuery("nextToken")
        nextToken: NextToken
    }

    output := {
        @required
        items: SnapshotSummaryList

        nextToken: NextToken
    }
}

structure Function {
    @required
    functionId: ResourceId

    @required
    arn: Arn

    @required
    name: ResourceName

    @required
    status: ResourceStatus

    description: String
    createdAt: Timestamp
    updatedAt: Timestamp
    tags: TagList
    labels: TagMap
    settings: CommonSettings
    attributes: AttributeMap
    capacity: Integer
    sizeBytes: Long
}

structure FunctionSummary {
    @required
    functionId: ResourceId

    @required
    arn: Arn

    @required
    name: ResourceName

    @required
    status: ResourceStatus

    createdAt: Timestamp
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
        name: ResourceName

        description: String
        tags: TagList
        labels: TagMap
        settings: CommonSettings
        attributes: AttributeMap
        capacity: Integer

        @idempotencyToken
        clientToken: ClientToken
    }

    output := {
        @required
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
        functionId: ResourceId
    }

    output := {
        @required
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
        functionId: ResourceId

        description: String
        tags: TagList
        labels: TagMap
        settings: CommonSettings
        attributes: AttributeMap
        capacity: Integer
    }

    output := {
        @required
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
        filters: FilterList

        @httpQuery("maxResults")
        maxResults: MaxResults

        @httpQuery("nextToken")
        nextToken: NextToken
    }

    output := {
        @required
        items: FunctionSummaryList

        nextToken: NextToken
    }
}

structure Queue {
    @required
    queueId: ResourceId

    @required
    arn: Arn

    @required
    name: ResourceName

    @required
    status: ResourceStatus

    description: String
    createdAt: Timestamp
    updatedAt: Timestamp
    tags: TagList
    labels: TagMap
    settings: CommonSettings
    attributes: AttributeMap
    capacity: Integer
    sizeBytes: Long
}

structure QueueSummary {
    @required
    queueId: ResourceId

    @required
    arn: Arn

    @required
    name: ResourceName

    @required
    status: ResourceStatus

    createdAt: Timestamp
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
        name: ResourceName

        description: String
        tags: TagList
        labels: TagMap
        settings: CommonSettings
        attributes: AttributeMap
        capacity: Integer

        @idempotencyToken
        clientToken: ClientToken
    }

    output := {
        @required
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
        queueId: ResourceId
    }

    output := {
        @required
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
        queueId: ResourceId

        description: String
        tags: TagList
        labels: TagMap
        settings: CommonSettings
        attributes: AttributeMap
        capacity: Integer
    }

    output := {
        @required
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
        filters: FilterList

        @httpQuery("maxResults")
        maxResults: MaxResults

        @httpQuery("nextToken")
        nextToken: NextToken
    }

    output := {
        @required
        items: QueueSummaryList

        nextToken: NextToken
    }
}

structure Topic {
    @required
    topicId: ResourceId

    @required
    arn: Arn

    @required
    name: ResourceName

    @required
    status: ResourceStatus

    description: String
    createdAt: Timestamp
    updatedAt: Timestamp
    tags: TagList
    labels: TagMap
    settings: CommonSettings
    attributes: AttributeMap
    capacity: Integer
    sizeBytes: Long
}

structure TopicSummary {
    @required
    topicId: ResourceId

    @required
    arn: Arn

    @required
    name: ResourceName

    @required
    status: ResourceStatus

    createdAt: Timestamp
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
        name: ResourceName

        description: String
        tags: TagList
        labels: TagMap
        settings: CommonSettings
        attributes: AttributeMap
        capacity: Integer

        @idempotencyToken
        clientToken: ClientToken
    }

    output := {
        @required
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
        topicId: ResourceId
    }

    output := {
        @required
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
        topicId: ResourceId

        description: String
        tags: TagList
        labels: TagMap
        settings: CommonSettings
        attributes: AttributeMap
        capacity: Integer
    }

    output := {
        @required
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
        filters: FilterList

        @httpQuery("maxResults")
        maxResults: MaxResults

        @httpQuery("nextToken")
        nextToken: NextToken
    }

    output := {
        @required
        items: TopicSummaryList

        nextToken: NextToken
    }
}

structure Stream {
    @required
    streamId: ResourceId

    @required
    arn: Arn

    @required
    name: ResourceName

    @required
    status: ResourceStatus

    description: String
    createdAt: Timestamp
    updatedAt: Timestamp
    tags: TagList
    labels: TagMap
    settings: CommonSettings
    attributes: AttributeMap
    capacity: Integer
    sizeBytes: Long
}

structure StreamSummary {
    @required
    streamId: ResourceId

    @required
    arn: Arn

    @required
    name: ResourceName

    @required
    status: ResourceStatus

    createdAt: Timestamp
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
        name: ResourceName

        description: String
        tags: TagList
        labels: TagMap
        settings: CommonSettings
        attributes: AttributeMap
        capacity: Integer

        @idempotencyToken
        clientToken: ClientToken
    }

    output := {
        @required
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
        streamId: ResourceId
    }

    output := {
        @required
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
        streamId: ResourceId

        description: String
        tags: TagList
        labels: TagMap
        settings: CommonSettings
        attributes: AttributeMap
        capacity: Integer
    }

    output := {
        @required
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
        filters: FilterList

        @httpQuery("maxResults")
        maxResults: MaxResults

        @httpQuery("nextToken")
        nextToken: NextToken
    }

    output := {
        @required
        items: StreamSummaryList

        nextToken: NextToken
    }
}
