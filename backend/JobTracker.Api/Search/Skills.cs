using System.Text.RegularExpressions;

namespace JobTracker.Api.Search;

/// <summary>
/// The skills the match percentage knows (see JobMatcher), and finding them in a text. A skill that isn't here is
/// neither counted for nor against a job, so adding one to the table makes the percentage better.
/// </summary>
public static partial class Skills
{
    /// <summary>What a skill is, for "Java, Go or C#": one skill of the same kind is enough there.</summary>
    public enum Kind { Other, Language, Frontend, Backend, Database, Queue, Cloud, Infrastructure, Ci, Monitoring, Testing, Data, Office }

    private const StringComparison AnyCase = StringComparison.OrdinalIgnoreCase;

    // Kind: the skills, separated by ";". A skill: its name, then other ways to write it after "=".
    // "!" before a word: only with exactly these capitals, as it's also an everyday word ("react quickly").
    private static readonly (Kind Kind, string Skills)[] Table =
    [
        (Kind.Language, "C#=csharp;Java;JavaScript=JS,ES6;TypeScript;Python;C++=cpp;Ruby;PHP;Kotlin;!Swift;Objective-C;!Rust;Scala;Elixir;Erlang;Perl;MATLAB;!Dart;Bash=shell scripting,shell scripts;PowerShell;Groovy;Clojure;Haskell;Solidity"),
        (Kind.Frontend, "Angular=AngularJS,Angular.js;!React=React.js,ReactJS;Vue=Vue.js,VueJS;Next.js=NextJS;Svelte;Redux;RxJS;HTML=HTML5;CSS=CSS3,SCSS,SASS;Tailwind;Webpack;jQuery;React Native;Flutter;Blazor;WPF;Electron"),
        (Kind.Backend, ".NET=dotnet,.NET Core,.NET Framework;ASP.NET=ASP.NET Core,ASP.NET MVC,Web API;Entity Framework=EF Core,Entity Framework Core;Node.js=NodeJS,!Node;NestJS=Nest.js;!Express=Express.js,ExpressJS;!Spring=Spring Boot,SpringBoot;Django;!Flask;FastAPI;Ruby on Rails=!Rails;Laravel;Hibernate"),
        (Kind.Database, "SQL Server=MSSQL,MS SQL,Microsoft SQL,T-SQL,Azure SQL;PostgreSQL=Postgres;MySQL=MariaDB;Oracle;MongoDB=Mongo;Redis;Elasticsearch=Elastic Search,OpenSearch;Cassandra=ScyllaDB;DynamoDB;CosmosDB=Cosmos DB;SQLite;Neo4j;ClickHouse;Couchbase"),
        (Kind.Queue, "Kafka;RabbitMQ=Rabbit MQ;Azure Service Bus=Service Bus;AWS SQS=SQS,SNS;NATS;Pub/Sub=PubSub"),
        (Kind.Cloud, "AWS=Amazon Web Services;Azure;Google Cloud=GCP,Google Cloud Platform"),
        (Kind.Infrastructure, "Docker=containers,containerization;Kubernetes=K8s,EKS,AKS,GKE;Terraform=IaC,Infrastructure as Code;Ansible;!Helm;Pulumi;CloudFormation;Linux=Unix;Nginx;Istio=service mesh;OpenShift;Serverless=AWS Lambda,Azure Functions"),
        (Kind.Ci, "CI/CD=CICD,CI-CD,continuous integration,continuous delivery,continuous deployment;Jenkins;GitHub Actions;GitLab CI=GitLab CI/CD;Azure DevOps;CircleCI;ArgoCD=Argo CD"),
        (Kind.Monitoring, "Grafana;Prometheus;Datadog;New Relic;Splunk;OpenTelemetry;Kibana=ELK;Sentry"),
        (Kind.Testing, "Selenium;Playwright;Cypress;Jest;JUnit;NUnit;xUnit;pytest;Postman;Unit testing=unit tests,TDD,test-driven development;Test automation=automated testing,automated tests,automation testing,automation framework"),
        (Kind.Data, "Pandas;NumPy;PyTorch;TensorFlow;scikit-learn=sklearn;Apache Spark=!Spark,PySpark;Hadoop;Airflow;dbt;Snowflake;BigQuery;Redshift;Databricks;Tableau;Power BI=PowerBI;Looker;ETL=data pipelines,data pipeline;Machine learning=ML models,deep learning;LLMs=LLM,large language models,generative AI,GenAI"),
        (Kind.Other, "SQL;NoSQL;Git=GitHub,GitLab,Bitbucket;REST APIs=!REST,RESTful,REST API;GraphQL;gRPC;WebSockets=WebSocket,SignalR;Microservices=micro-services,microservice;Distributed systems=distributed system;Event-driven architecture=event-driven,event driven;System design=software architecture;Object-oriented design=OOP,OOD,object-oriented,object oriented;Design patterns;Multithreading=multi-threading,multi-threaded,concurrency;Networking=TCP/IP;Agile=Scrum,Kanban;Embedded=firmware,RTOS;Cybersecurity=information security,application security,AppSec;Penetration testing=pentesting;Android;iOS;Unity;AI coding tools=GitHub Copilot,Claude Code,Cursor IDE;Jira=Confluence"),
        (Kind.Office, "!Excel=Microsoft Excel,Google Sheets;PowerPoint;HubSpot;SAP;NetSuite;Zendesk;Figma;!Sketch;Photoshop;Illustrator;User research=UX research,usability testing;Product management=product roadmap;Project management=PMP;SEO;Google Ads=PPC;Google Analytics;A/B testing=AB testing;Content marketing;Copywriting;Account management;Business development;Cold calling=outbound sales,prospecting;Financial modeling=financial modelling,financial analysis;Accounting=bookkeeping,GAAP,IFRS;Payroll;Recruiting=talent acquisition,sourcing candidates;Customer support=customer service,technical support;Customer success;B2B sales"),
    ];

    // Knowing the first means knowing the others too (used for the resume only).
    private static readonly Dictionary<string, string[]> Implies = new()
    {
        ["C#"] = [".NET", "Object-oriented design"], [".NET"] = ["C#", "Object-oriented design"], ["Java"] = ["Object-oriented design"],
        ["C++"] = ["Object-oriented design"], ["ASP.NET"] = [".NET", "C#", "REST APIs", "Object-oriented design"], ["Entity Framework"] = [".NET", "C#", "SQL"],
        ["TypeScript"] = ["JavaScript"], ["Angular"] = ["TypeScript", "JavaScript", "HTML", "CSS"], ["React"] = ["JavaScript", "HTML", "CSS"],
        ["Vue"] = ["JavaScript", "HTML", "CSS"], ["Next.js"] = ["React", "JavaScript"], ["Node.js"] = ["JavaScript"], ["NestJS"] = ["Node.js", "TypeScript", "JavaScript"],
        ["Express"] = ["Node.js", "JavaScript"], ["Spring"] = ["Java"], ["Hibernate"] = ["Java"], ["Django"] = ["Python"], ["Flask"] = ["Python"],
        ["FastAPI"] = ["Python"], ["Ruby on Rails"] = ["Ruby"], ["Laravel"] = ["PHP"], ["Pandas"] = ["Python"], ["PyTorch"] = ["Python", "Machine learning"],
        ["TensorFlow"] = ["Machine learning"], ["scikit-learn"] = ["Python", "Machine learning"],
        ["SQL Server"] = ["SQL"], ["PostgreSQL"] = ["SQL"], ["MySQL"] = ["SQL"], ["Oracle"] = ["SQL"], ["SQLite"] = ["SQL"],
        ["MongoDB"] = ["NoSQL"], ["DynamoDB"] = ["NoSQL"], ["Cassandra"] = ["NoSQL"], ["CosmosDB"] = ["NoSQL"], ["Redis"] = ["NoSQL"],
        ["Kubernetes"] = ["Docker"], ["Helm"] = ["Kubernetes", "Docker"], ["OpenShift"] = ["Kubernetes", "Docker"],
        ["Jenkins"] = ["CI/CD"], ["GitHub Actions"] = ["CI/CD", "Git"], ["GitLab CI"] = ["CI/CD", "Git"], ["Azure DevOps"] = ["CI/CD", "Git"],
        ["CircleCI"] = ["CI/CD"], ["ArgoCD"] = ["CI/CD"], ["Kafka"] = ["Event-driven architecture"], ["RabbitMQ"] = ["Event-driven architecture"],
        ["Microservices"] = ["Distributed systems"], ["xUnit"] = ["Unit testing"], ["NUnit"] = ["Unit testing"], ["JUnit"] = ["Unit testing"],
        ["Jest"] = ["Unit testing"], ["pytest"] = ["Unit testing"], ["Selenium"] = ["Test automation"], ["Playwright"] = ["Test automation"], ["Cypress"] = ["Test automation"],
    };

    private static readonly Dictionary<string, Kind> Kinds = new() { ["Go"] = Kind.Language };
    private static readonly Dictionary<string, string> ByAnyCase = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> ByExactCase = [];
    private static readonly Regex AnyCasePattern;
    private static readonly Regex ExactCasePattern;

    static Skills()
    {
        foreach (var (kind, skills) in Table)
            foreach (var skill in skills.Split(';'))
            {
                var parts = skill.Split('=', 2);
                var name = parts[0].TrimStart('!');
                Kinds.Add(name, kind);
                foreach (var word in parts[1..].SelectMany(p => p.Split(',')).Prepend(parts[0]))
                {
                    if (word.StartsWith('!')) ByExactCase.Add(word[1..], name);
                    else ByAnyCase.Add(word, name);
                }
            }
        AnyCasePattern = Pattern(ByAnyCase.Keys, RegexOptions.IgnoreCase);
        ExactCasePattern = Pattern(ByExactCase.Keys, RegexOptions.None);
    }

    /// <summary>Whole words only, the longest first: "React Native" isn't React, nor "JavaScript" Java.</summary>
    private static Regex Pattern(IEnumerable<string> words, RegexOptions options) =>
        new(@"(?<![\p{L}\p{N}])(?:" + string.Join("|", words.OrderByDescending(w => w.Length).Select(Regex.Escape)) + @")(?![\p{L}\p{N}#+])",
            options | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static Kind KindOf(string skill) => Kinds[skill];

    /// <summary>The skills named in a text.</summary>
    public static HashSet<string> In(string text)
    {
        var found = new HashSet<string>();
        foreach (Match m in AnyCasePattern.Matches(text)) found.Add(ByAnyCase[m.Value]);
        foreach (Match m in ExactCasePattern.Matches(text))
            if (!(m.Value == "React" && text.AsSpan(m.Index + m.Length).StartsWith(" Native", AnyCase))) found.Add(ByExactCase[m.Value]);
        if (GoLanguage().IsMatch(text)) found.Add("Go");
        return found;
    }

    /// <summary>The skills in a resume, with those that come with them ("Angular" means TypeScript too).</summary>
    public static HashSet<string> InResume(string text)
    {
        var found = In(text);
        foreach (var skill in found.ToList())
            if (Implies.TryGetValue(skill, out var more)) found.UnionWith(more);
        return found;
    }

    // "Go" the language: in a list of languages or after "in", "with"..., not "go to market" or "Go beyond".
    [GeneratedRegex(@"(?<![\p{L}\p{N}])(?:[Gg]olang(?![\p{L}\p{N}])|(?:(?<=[,/(:•\-]\s?)|(?<=\b(?:in|with|or|and|using|of)\s)|(?<=^\s*))Go(?=\s*[,/();.]|\s+(?:and|or|developer|engineer|services?|programming)\b|\s*$)(?!\.\w))", RegexOptions.Multiline)]
    private static partial Regex GoLanguage();
}
