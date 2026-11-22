# NIBRS data element and data value guidance

Condensed from section 4.4, "Clarification of Specific Data Elements and Data Values", of the FBI 2023.0 NIBRS User Manual (06/30/2023).

The lists of valid codes live in `data-elements-1-22.md` and `data-elements-23-52.md`, which follow the FBI 2025.0 NIBRS Technical Specification (the authority for valid codes); this file explains what the elements and values mean and how to choose between values.

Changes the 2025.0 specification made after the manual was published are flagged inline on lines starting `**Changed in 2025.0:**`.

## Contents

<!-- TOC -->

Text in double quotes is verbatim from the manual. In quoted text, LEA = law enforcement agency, LE = law enforcement, LEO = law enforcement officer. Comments of the form `<!-- VERIFY: ... -->` mark places where the source text is garbled or ambiguous.

## Data Element 1 (ORI)

**Purpose:** Identifies the contributing agency. An ORI (Originating Agency Identifier) is "a unique nine-character identifier the NCIC has assigned to each LEA in coordination with the CJIS Systems Officer (CSO)."

**Entry guidance:**
- Mandatory in each NIBRS submission.

## Data Element 1A (Federal Judicial District)

**Purpose:** For federal submissions only. Describes where the crime took place by designating the federal judicial district (JD) in which the incident occurred. A federal judicial district is "a defined legal district that denotes a territory for which a federal court has jurisdiction"; the JD describes what court will hear a federal case.

**Entry guidance:**
- Mandatory for federal submitters. The manual's heading marks the element "For Federal Submissions Only".
- "There are currently 95 federal judicial districts across the United States and its territories."
- Federal agencies can reflect the incident location as the JD code to give a better geographical location of the incident.
- The manual tabulates a three-digit NIBRS code and an XML literal value for each district (for example, Alabama, Middle District = 002, `ALABAMA_MIDDLE`). That code table is not reproduced here.

## Data Element 2 (Incident Number)

**Purpose:** "the number assigned by the reporting agency to each Group A Incident Report to uniquely identify the incident (e.g., the LEA's case number)."

**Entry guidance:**
- Mandatory in each NIBRS submission.
- If Group A Incident Report data are furnished to outside entities for research purposes, the FBI encrypts the incident numbers before dissemination so the recipient cannot identify the actual case.
- Agencies may also encrypt their incident numbers before sending them to the FBI.

## Data Element 2A (Cargo Theft)

**Purpose:** Indicates whether the incident involved a cargo theft.

**Entry guidance:**
- FBI UCR definition of cargo theft: "the criminal taking of any cargo including, but not limited to, goods, chattels, money, or baggage that constitutes, in whole or in part, a commercial shipment of freight moving in commerce, from any pipeline system, railroad car, motor truck, or other vehicle, or from any tank or storage facility, station house, platform, or depot, or from any vessel or wharf, or from any aircraft, air terminal, airport, aircraft terminal or air freight station, warehouse, freight distribution facility, or freight consolidation facility. For purposes of this definition, cargo shall be deemed as moving in commerce at all points between the point of origin and the final destination, regardless of any temporary stop while awaiting transshipment or otherwise."
- The two key phrases are "commercial shipment" and "in the supply chain". To classify an incident as cargo theft, the items must be part of a commercial shipment and must be in the supply chain (i.e., moving in commerce).
- Thefts of goods being delivered to a business from United Parcel Service (UPS), Federal Express (FedEx), the U.S. Postal Service, etc., are cargo until the items arrive at the business or final distribution point. Once the business receives the items (personnel at the company sign for the goods), the goods are no longer cargo because they are outside the supply chain.
- The manual continues: "Therefore, LEAs should not consider deliveries from UPS, FedEx, to individuals or other businesses (e.g., flowers, pizza, electronics, appliances, etc.) to be cargo because they are outside of the supply chain." <!-- VERIFY: this sentence sits in tension with the preceding rule that goods being delivered to a business are cargo until received; quoted as printed, source line 3762 -->
- Cargo theft-related offenses: 120 = Robbery; 210 = Extortion/Blackmail; 220 = Burglary/Breaking and Entering; 23D = Theft From Building; 23F = Theft From Motor Vehicle; 23H = All Other Larceny; 240 = Motor Vehicle Theft; 26A = False Pretenses/Swindle/Confidence Game; 26B = Credit Card/Automated Teller Machine Fraud; 26C = Impersonation; 26E = Wire Fraud; 26F = Identity Theft; 26G = Hacking/Computer Invasion; 270 = Embezzlement; 510 = Bribery.
- Values: Y = Yes; N = No; (blank) = Not a Cargo Theft offense.

**Examples:** (cargo theft scenarios in the manual, with the offense code each illustrates)
- Four masked men conducted an armed robbery at a trucking facility; two held the guards at gunpoint while the other two drove off in an idling truck with the cargo (120 = Robbery).
- Suspects boarded a slow-moving freight train carrying cargo from the freight yard to numerous destinations, broke into the shipping containers with tools and threw merchandise to accomplices on the ground (220 = Burglary/Breaking and Entering).
- A subject used a stolen commercial driver's license to enter a trucking company (26F = Identity Theft), then drove away with the vehicle and the cargo in the trailer (220 = Burglary/Breaking and Entering).
- An unknown subject hacked a shipping company's computer system (26G = Hacking/Computer Invasion) and redirected a shipment to an alternate location, where the cargo was taken from the back of a box truck on the docks (23F = Theft From Motor Vehicle).

## Data Element 3 (Incident Date)

**Purpose:** The year, month, and day (YYYYMMDD) when the incident occurred "or the beginning of the time period in which it occurred, as appropriate." The element also carries the report date indicator and the hour of the incident.

**Entry guidance:**
- Mandatory in each NIBRS submission.
- The element includes the report date indicator (R = Report Date) and the incident hour (00-23).
- If the incident date is unknown, enter the date of the report with the indicator R = Report.
- If the incident hour is unknown, leave the hour blank.
- Hour: on or between midnight and 0059 enter 00; on or between 0100 and 0159 enter 01; on or between 2300 and 2359 enter 23; etc.
- If the incident occurred at exactly midnight, consider that it occurred at the beginning of the next day, "as if the crime occurred at 1 minute past midnight": enter 00 for the hour along with the next day's date.

**Examples:**
- A robbery at 9:30 p.m. on July 2, 2018: `20180702 21`.
- A kidnapping that started at 11:30 p.m. on November 1, 2018, and ended on November 16, 2018: `20181101 23` (the beginning of the period).
- An incident at midnight between December 31, 2017, and January 1, 2018: `20180101 00`.
- Date and hour of the incident unknown, report dated March 15, 2018: enter the report date followed by R = Report Date. The manual prints this entry as `20150318R`, which does not match the stated report date; under the YYYYMMDD rule the date portion would be 20180315. <!-- VERIFY: printed entry "20150318R" is inconsistent with "March 15, 2018", source line 3856 -->

## Data Element 4 (Cleared Exceptionally)

**Purpose:** Indicates whether the agency cleared the incident by exceptional means.

**Entry guidance:**
- In a multiple-offense incident, the exceptional clearance of one offense clears the entire incident.
- Do not confuse exceptionally clearing an incident with administratively closing an investigation.
- An incident cannot be cleared exceptionally if it was previously or is concurrently cleared by arrest (i.e., if an Arrestee Segment (Level 6) was/is submitted).
- To clear an offense by exceptional means, ALL four of the following conditions must be met:
  1. "The LEA investigation must have clearly and definitely established the identity of at least one offender."
  2. "The LEA must have sufficient probable cause to support arresting, charging, and prosecuting the offender."
  3. "The LEA must know the exact location of the offender so they could make an arrest if circumstances did not prevent it."
  4. "There must be a reason outside the control of the LEA preventing the arrest, charging, and turning over for prosecution. (i.e., A through E)." <!-- VERIFY: the manual numbers only conditions 1-3; this unnumbered indented paragraph is read as the fourth condition, source lines 3912-3914 -->
- If an incident was not cleared by either an arrest or exceptional means by the time the initial Group A Incident Report is submitted, enter N = Not Applicable.
- If an offender is arrested after the Group A Incident Report was submitted, update the previously submitted report with an Arrestee Segment. Submitting an Arrestee Segment automatically clears the incident; this element should still contain N = Not Applicable.

**Value definitions:**

| Code | Value | Manual's definition or clarification |
|---|---|---|
| A | Death of Offender | No parenthetical definition. In the manual's example, a kidnapper holding a hostage killed himself when police surrounded the building; the Kidnapping is reported and cleared exceptionally by A. |
| B | Prosecution Declined | "by the prosecutor for other than lack of probable cause" |
| C | In Custody of Other Jurisdiction | "includes extradition denied". Since January 1, 2011, used "for cases in which extraditions are formally denied or in circumstances where an offender committed offenses in two jurisdictions and was arrested in one of the jurisdictions. The LEA in the jurisdiction not reporting the arrest should report this data value when they become aware of the arrest." |
| D | Victim Refused to Cooperate | "in the prosecution" |
| E | Juvenile/No Custody | "the handling of a juvenile without taking him/her into custody, but rather by oral or written notice given to the parents or legal guardian in a case involving a minor offense, such as petty larceny" |
| N | Not Applicable | "not cleared exceptionally". Also the value that remains when the incident is cleared by arrest (through an Arrestee Segment) or is not cleared at all. |

**Examples:**
- A kidnapper who was holding a hostage killed himself when the building in which he had barricaded himself was surrounded by police: report the Kidnapping and clear it exceptionally by A = Death of Offender.

## Data Element 5 (Exceptional Clearance Date)

**Purpose:** The date (YYYYMMDD) the incident is cleared by exceptional means.

**Entry guidance:**
- Entered when a value other than N = Not Applicable is entered in Data Element 4 (Cleared Exceptionally).

## Exceptional Clearance Offense Code (supplementary data element)

**Purpose:** An unnumbered element the manual describes between Data Elements 5 and 6: "a supplementary data element used to enter the original incident's offense(s) to enable identification of the offense(s) the LEA is exceptionally clearing."

**Entry guidance:**
- Used only when Data Element 4 indicates the agency is clearing the incident exceptionally.

## Data Element 6 (UCR Offense Code)

**Purpose:** The data values of the ten most serious Group A offenses occurring in the incident (as determined by the reporting agency).

**Entry guidance:**
- A minimum of one Offense Segment must be included in a Group A Incident.
- Submit only one offense for each reported UCR Offense Code, even though there may have been more than one victim of the crime.
- Report each offense "if it is a separate, distinct crime, rather than just a part of another offense."
- Lesser included offenses "are offenses where one offense is an element of another offense and cannot be reported as having happened to the victim along with the other offense."
- Mutually exclusive offenses "are offenses that cannot occur to the same victim according to UCR definitions."
- For more about mutually exclusive/lesser included offenses the manual refers to the NIBRS Technical Specification, Data Element 24 (Victim Connected to UCR Offense Code). The complete listing of Group A offenses is in the manual's Section 2.3, Group A and Group B Offense Listing.

**Changed in 2025.0:** Offense 11D, called "Fondling" in the 2023.0 manual, was renamed "Criminal Sexual Contact". This file uses the new name wherever the manual's offense lists print 11D = Fondling.

**Examples:**
- Every robbery includes an element of assault, so report only Robbery. If during a Robbery the offender forces the victim to engage in sexual relations, report both Robbery and Rape, "because forced sexual intercourse is not an element of robbery."

## Data Element 7 (Offense Attempted/Completed)

**Purpose:** Indicates whether each offense in the incident was attempted or completed.

**Entry guidance:**
- When an offense occurs more than once within an incident and one of the instances was completed, consider all of the instances of the offense completed.
- "Attempted Murder should be reported as Aggravated Assault, and all Assault offenses should be coded as C = Completed."
- Values listed in the manual: A = Attempted; C = Completed.

**Changed in 2025.0:** The specification added U = Unfounded. The 2023.0 manual predates this value and gives no guidance for it.

## Data Element 8 (Offender Suspected of Using)

**Purpose:** Indicates whether any of the offenders in the incident were suspected of consuming alcohol or using drugs/narcotics during or shortly before the incident, or of using computer equipment to perpetrate the crime.

**Entry guidance:**
- Up to three types of activity may be entered per offense type.
- Values listed in the manual: A = Alcohol; C = Computer Equipment (Handheld Devices); D = Drugs/Narcotics; N = Not Applicable.
- N = Not Applicable is marked "(Mutually Exclusive)": it is not entered together with another value.

**Changed in 2025.0:** The specification added R = Drone/Unmanned aircraft system. The 2023.0 manual predates this value and gives no guidance for it.

**Examples:**
- A driver swerved into oncoming traffic and a passenger in the other vehicle died. Phone records showed a series of texts sent and received immediately before the crash, and the driver was arrested for negligent manslaughter due to driving distracted while using a cell/smartphone: score C = Computer Equipment (Handheld Devices).
- A driver fleeing a traffic stop exceeded 100 mph and caused a fatal crash, and was charged with Negligent Manslaughter as a result of reckless driving: report N = Not Applicable.

## Data Element 8A (Bias Motivation)

**Purpose:** Indicates whether an offense was motivated by the offender's bias and, if so, what type of bias.

**Entry guidance:**
- Up to five bias motivations may be entered per offense type.
- "Because of the difficulty of ascertaining the offender's subjective motivation, LEAs should report a bias motivation only if investigation reveals sufficient objective facts to lead a reasonable and prudent person to conclude the offender's actions were motivated, in whole or in part, by bias against race/ethnicity/ancestry, religion, disability, gender, gender identity, or sexual orientation."
- Unless the bias for a hate crime falls into one of the FBI UCR Program bias categories, the agency should report zero hate crime data, which is reported as 88 = None.
- Incidents not involving any facts indicating bias motivation on the part of the offender are reported as 88 = None.
- Incidents involving ambiguous facts ("some facts are present but are not conclusive") are reported as 99 = Unknown.
- When an offense is initially classified as 99 = Unknown and subsequent investigation reveals the crime was motivated by bias, or that no bias was found, the agency must update its original submission.

**Value definitions:** (the manual defines the values by grouping them into bias categories; only 88 and 99 carry their own definitions)

| Code | Value | Manual's definition or clarification |
|---|---|---|
| 11 | Anti-White | Bias category: Race/Ethnicity/Ancestry |
| 12 | Anti-Black or African American | Bias category: Race/Ethnicity/Ancestry |
| 13 | Anti-American Indian or Alaska Native | Bias category: Race/Ethnicity/Ancestry |
| 14 | Anti-Asian | Bias category: Race/Ethnicity/Ancestry |
| 15 | Anti-Multiple Races, Group | Bias category: Race/Ethnicity/Ancestry |
| 16 | Anti-Native Hawaiian or Other Pacific Islander | Bias category: Race/Ethnicity/Ancestry |
| 31 | Anti-Arab | Bias category: Race/Ethnicity/Ancestry |
| 32 | Anti-Hispanic or Latino | Bias category: Race/Ethnicity/Ancestry |
| 33 | Anti-Other Race/Ethnicity/Ancestry | Bias category: Race/Ethnicity/Ancestry |
| 21 | Anti-Jewish | Bias category: Religion |
| 22 | Anti-Catholic | Bias category: Religion |
| 23 | Anti-Protestant | Bias category: Religion |
| 24 | Anti-Islamic (Muslim) | Bias category: Religion |
| 25 | Anti-Other Religion | Bias category: Religion |
| 26 | Anti-Multiple Religions, Group | Bias category: Religion |
| 27 | Anti-Atheism/Agnosticism | Bias category: Religion |
| 28 | Anti-Church of Jesus Christ | Bias category: Religion |
| 29 | Anti-Jehovah's Witness | Bias category: Religion |
| 81 | Anti-Eastern Orthodox (Greek, Russian, etc.) | Bias category: Religion |
| 82 | Anti-Other Christian | Bias category: Religion |
| 83 | Anti-Buddhist | Bias category: Religion |
| 84 | Anti-Hindu | Bias category: Religion |
| 85 | Anti-Sikh | Bias category: Religion |
| 41 | Anti-Gay (Male) | Bias category: Sexual Orientation |
| 42 | Anti-Lesbian (Female) | Bias category: Sexual Orientation |
| 43 | Anti-Lesbian, Gay, Bisexual, or Transgender (Mixed Group) | Bias category: Sexual Orientation |
| 44 | Anti-Heterosexual | Bias category: Sexual Orientation |
| 45 | Anti-Bisexual | Bias category: Sexual Orientation |
| 51 | Anti-Physical Disability | Bias category: Disability |
| 52 | Anti-Mental Disability | Bias category: Disability |
| 61 | Anti-Male | Bias category: Gender |
| 62 | Anti-Female | Bias category: Gender |
| 71 | Anti-Transgender | Bias category: Gender Identity |
| 72 | Anti-Gender Non-Conforming | Bias category: Gender Identity |
| 88 | None | Category: None/Unknown. "no bias". Used when no facts indicate bias motivation, and to report zero hate crime data. |
| 99 | Unknown | Category: None/Unknown. "offender's motivation not known". Used when the facts are ambiguous (some facts are present but are not conclusive); must be updated once investigation resolves it. |

**Examples:**
- A group of white males attacked a black motorist who had stopped to repair a flat tire in a predominantly white neighborhood, using a recognized anti-black epithet and telling him blacks were not welcome there (Aggravated Assault): report 12 = Anti-Black or African American, because the victim and offenders were of different races, the offenders used a racial epithet, and the facts reveal no other reason for the attack.
- Arson at a group home for persons with psychiatric disabilities, after neighbors had voiced anger about the home and a witness heard a man say he would "burn them out" (Aggravated Assault of 12 victims and one Arson): report 52 = Anti-Mental Disability.
- A juvenile snatched a Jewish woman's purse, knocked her down and used an anti-Jewish epithet; the offender's identity and motive are not known (Robbery). Because the facts are ambiguous, report 99 = Unknown, not a bias motivation, unless the investigation positively concludes that bias was a contributing factor. If an offender is arrested and investigation resolves the question, report either 88 = None or the appropriate bias code.
- Unknown persons broke into a synagogue, destroyed priceless religious objects, painted a swastika and wrote "Death to Jews"; other valuable items were present but none were stolen (Burglary and Destruction/Damage/Vandalism of Property): report 21 = Anti-Jewish, because of the destroyed religious objects and anti-Semitic graffiti and because theft did not appear to be the motive.
- A white male attacked a Japanese-American male with a tire iron after the two had exchanged racial insults in a bar, the offender having started it with an anti-Japanese epithet and a complaint about Japanese taking jobs from Americans (Aggravated Assault): report 14 = Anti-Asian, based on the difference in race, the exchange of racial insults, and the absence of other reasons for the attack.
- A rock bearing a disparaging message about the owner's Arab ancestry was thrown through the window of a Syrian-owned store with Arabic signage, gashing the owner's head (Aggravated Assault and Destruction/Damage/Vandalism of Property): report 31 = Anti-Arab, since the evidence indicates the victim was targeted due to his ancestral descent.
- A street gang beat three Hindu men into comas while shouting a well-known Hindu epithet (Aggravated Assault, 3 victims): report 84 = Anti-Hindu.
- An assailant shoved a Sikh pedestrian to the ground, forcibly pulled his Dastaar (Sikh turban) and said "we don't want your kind in the neighborhood" (Aggravated Assault): report 85 = Anti-Sikh.

## Data Element 9 (Location Type)

**Purpose:** The type of location/premises where each offense in an incident took place.

**Entry guidance:**
- Reported for each offense in the incident.
- For many incidents there is more than one possible choice. Personnel "should use their best judgment in reporting the most specific location type after investigating the crime and considering the circumstances surrounding the location and the offender's intent during the commission of the crime."
- "Because the geographic location of an incident is not always the same as the functional location of the incident, the FBI's UCR Program relies on LEAs to report the most appropriate location type."
- Sometimes the location can be determined by the offender's intent during the commission of the crime.
- From the manual's examples: 58 = Cyberspace is entered when the crime could not have been committed, in the manner in which it occurred, had the internet/cyberspace not been available. A computer being used, or the fact that the internet exists, does not by itself make the location cyberspace.
- 25 = Other/Unknown is for any location that does not fit one of the other defined values, or when the location of the incident is unknown.

**Value definitions:** (third column is the manual's "Data Value Includes" text and notes)

| Code | Value | Manual's definition or clarification |
|---|---|---|
| 01 | Air/Bus/Train Terminal | airports; bus, boat, ferry, or train stations and terminals |
| 02 | Bank/Savings and Loan | financial institutions, whether in a separate building or inside of another store. Note: does not include payday-lender type businesses (see data value 24). |
| 03 | Bar/Nightclub | establishments primarily for entertainment, dancing, and the consumption of beverages |
| 04 | Church/Synagogue/Temple/Mosque | buildings for public religious activities, meetings, or worship |
| 05 | Commercial/Office Building | establishments that pertain to commerce and trade |
| 06 | Construction Site | all buildings/locations that are under some type of construction |
| 07 | Convenience Store | establishments primarily for convenience shopping, e.g., stores that include the sale of other items as well as gasoline |
| 08 | Department/Discount Store | establishments that are considered department stores and that sell a wide range of goods, etc. Note: use the data value that best describes the location in question. |
| 09 | Drug Store/Doctor's Office/Hospital | medical supply companies and buildings; stores that are primarily considered pharmacies; veterinary practices, veterinary hospitals, and medical practices |
| 10 | Field/Woods | areas that are primarily open fields or wooded areas. Note: does not include parks. |
| 11 | Government/Public Building | buildings primarily used for local, state, or federal offices or public businesses |
| 12 | Grocery/Supermarket | establishments primarily used for buying/selling food items, etc. |
| 13 | Highway/Road/Alley/Street/Sidewalk | open public ways for the passage of vehicles, people, and animals |
| 14 | Hotel/Motel/Etc. | when temporary lodging of transients is the main purpose. Note: does not include campgrounds or recreational vehicle parks. |
| 15 | Jail/Prison/Penitentiary/Corrections Facility | places for the confinement of persons in lawful detention or awaiting trial |
| 16 | Lake/Waterway/Beach | shorelines, lakes, streams, canals, or bodies of water other than swimming pools |
| 17 | Liquor Store | establishments primarily used for buying and selling alcoholic beverages |
| 18 | Parking/Drop Lot/Garage | areas primarily used for parking motorized vehicles and/or trailers, usually but not always commercial in nature. A garage that is attached to or detached from a residence should be reported as residence as a more specific location. |
| 19 | Rental Storage Facility | any mini-storage and/or self-storage buildings |
| 20 | Residence/Home | apartments, condominiums, townhouses, nursing homes, residential driveways, residential yards; extended/continuous care facilities. Note: this data value refers to permanent residences. |
| 21 | Restaurant | any commercial establishments that serve meals or refreshments; cafeterias |
| 23 | Service/Gas Station | establishments where motor vehicles are serviced and gasoline, oil, etc., are sold |
| 24 | Specialty Store | fur stores, jewelry stores, music stores, dress shops, and clothing stores, etc.; payday-lender type businesses |
| 25 | Other/Unknown | any location that does not fit one of the other defined data values, or when the location of the incident is unknown |
| 37 | Abandoned/Condemned Structure | buildings or structures that are completed but have been abandoned by the owner and are no longer being used. Note: does not include vacant rental property. Use the data value that best describes the property in question, e.g., a vacant rental house should be classified as 20 = Residence/Home, a vacant convenience store that is for rent as 07 = Convenience Store, etc. |
| 38 | Amusement Park | indoor or outdoor, permanent or temporary, movie theaters, arcade, commercial enterprises that offer rides, games, and other entertainment |
| 39 | Arena/Stadium/Fairgrounds/Coliseum | open-air or enclosed amphitheater-type areas designed and used for the presentation of sporting events, concerts, assemblies, etc. |
| 40 | ATM Separate from Bank | machines that provide the ability to make deposits and/or withdrawals using a bank card; ATM located inside a mall or store. Note: use 02 = Bank/Savings and Loan if the ATM is located at a banking facility. |
| 41 | Auto Dealership New/Used | businesses specifically designed for selling new and used motor vehicles. Note: also includes the parking lots and garages of these facilities. |
| 42 | Camp/Campground | areas used for setting up camps, including tent and recreational vehicle campsites |
| 44 | Daycare Facility | facilities that provide short-term supervision, recreation, and/or meals for adults or children during the daytime or at night; respite care facilities for seniors or for physically or mentally challenged individuals |
| 45 | Dock/Wharf/Freight/Modal Terminal | separate facility with platforms at which trucks, ships, or trains load or unload cargo. Note: does not include cargo bays attached to a department store or shopping mall; classify these as 08 = Department/Discount Store or 55 = Shopping Mall, respectively. |
| 46 | Farm Facility | facilities designed for agricultural production or devoted to the raising and breeding of animals, areas of water devoted to aquaculture, and/or all building or storage structures located there; grain bins. Note: classify the house on a farm as 20 = Residence/Home. |
| 47 | Gambling Facility/Casino/Race Track | indoor or outdoor facilities used to legally bet on the uncertain outcome of games of chance, contests, and/or races |
| 48 | Industrial Site | active manufacturing locations, factories, mills, plants, etc., specifically designed for the manufacturing of goods. Note: does not include abandoned facilities; classify these as 37 = Abandoned/Condemned Structure. |
| 49 | Military Installation | locations specifically designed and used for military operations |
| 50 | Park/Playground | areas of land set aside for public use usually maintained for recreational or ornamental purposes; soccer fields, baseball fields |
| 51 | Rest Area | designated areas, usually along a highway, where motorists can stop |
| 52 | School - College/University | institutions for the higher education of individuals, which gives instruction in specialized fields; community colleges; trade schools |
| 53 | School - Elementary/Secondary | institutions for the instruction of children from preschool through 12th grade |
| 54 | Shelter - Mission/Homeless | establishments that provide temporary housing for homeless individuals and/or families; venues set up as temporary shelters (e.g., a shelter set up in a church or school during a storm) |
| 55 | Shopping Mall | indoor or outdoor shopping areas and/or centers with multiple (two or more) stores and/or businesses; strip malls. Note: use the data value that best describes the location in question. |
| 56 | Tribal Lands | Native American reservations, communities, and/or trust lands. Note: the FBI's UCR Program intends that non-tribal LEAs will primarily use this data value. Tribal agencies should use the data value that best describes the location in question. |
| 57 | Community Center | public locations where members of a community gather for group activities, social activities, public information, and other purposes; they may sometimes be open for the whole community or for a specialized group within the greater community; Christian community center; Islamic community center; Jewish community center; youth clubs, etc. |
| 58 | Cyberspace | a virtual or internet-based network of two or more computers in separate locations which communicate either through wireless or wire connections. |

**Examples:**
- An offense at an elementary school playground during school hours can be classified as 53 = School - Elementary/Secondary. At the same physical location on a Saturday afternoon, when the school is not operating and the public may use the facility for recreation, 50 = Park/Playground is equally correct.
- A robbery committed during a church service held at a public facility routinely used for basketball games can be classified as 04 = Church/Synagogue/Temple/Mosque, since the building was being used for a public religious activity at the time of the crime.
- A business's computers were hacked from an external source and a customer then found credit cards and loans opened in his name: 26F = Identity Theft with 58 = Cyberspace, because the perpetrator obtained the data through the use of the internet and the crime could not have been committed in that manner had the internet not been available.
- A business's computers were physically stolen and a customer then found accounts opened in his name: 26F = Identity Theft with 08 = Department/Discount Store (the manual's example names the Target Corporation as the victim business). Not cyberspace related: "The fact the internet exists has nothing to do with the commission of this crime."
- A business reported that its computers were hacked from an internet address located abroad: 26G = Hacking/Computer Invasion with 58 = Cyberspace, because the crime could not have been committed if cyberspace had not been available.
- An employee used his computer to download and steal trade secret information from his company, fraudulently accessing folders he did not have access to: 26G = Hacking/Computer Invasion with 05 = Commercial/Office Building. Not cyberspace related: the subject used an internal system and could have accessed the information directly without using the Internet.

## Data Element 10 (Number of Premises Entered)

**Purpose:** The number of structures (premises) entered in a Burglary/Breaking and Entering to which the Hotel Rule applies.

**Entry guidance:**
- Used only if the crime is 220 = Burglary/Breaking and Entering and the Hotel Rule applies (the manual points to its definition of offense 220 for the Hotel Rule).
- In NIBRS the Hotel Rule includes rental storage facilities such as mini-storage and self-storage buildings. The element is therefore used if the offense is 220 and Data Element 9 (Location Type) is either 14 = Hotel/Motel/Etc. or 19 = Rental Storage Facility.
- Report the total number (up to 99) of individual rooms, units, suites, storage compartments, etc. entered. Valid range 01-99.
- For any other location type, make no entry; the element should be blank.

**Examples:**
- A burglar forcibly entered 11 rented storage compartments in a self-storage building and the owner/manager reported it: 220 in Data Element 6, 19 = Rental Storage Facility in Data Element 9, and 11 in this element.
- Burglary of a private residence: 220 with 20 = Residence/Home; because the location type is not 14 or 19, this element is left blank.

## Data Element 11 (Method of Entry)

**Purpose:** Reports whether the burglar(s) used force or no force to enter the structure.

**Entry guidance:**
- Used only if the offense is 220 = Burglary/Breaking and Entering.
- If both forced and unforced entries were involved in the crime, report F = Force, "since the entry was accomplished through the use of force."

**Value definitions:**

| Code | Value | Manual's definition or clarification |
|---|---|---|
| F | Force | "A forced entry is where the burglar used force of any degree or a mechanical contrivance of any kind (including a passkey or skeleton key) to unlawfully enter a building or other structure." Also include as forced entry "burglary by concealment inside a building followed by exiting the structure". |
| N | No Force | "An unforced entry is one where the burglar unlawfully entered through an unlocked door or window, but used no force." |

**Examples:**
- The offender(s) entered a building through an unlocked street door, then forced a locked office door and stole a laptop: since one door was forced, enter F = Force.

## Data Element 12 (Type Criminal Activity/Gang Information)

**Purpose:** Indicates the criminal activity or the gang involvement of the offenders for certain offenses, including Animal Cruelty.

**Entry guidance (criminal activity):**
- Agencies must report the type of criminal activity for incidents involving these offenses: 250 = Counterfeiting/Forgery; 280 = Stolen Property Offenses; 30C = Smuggling Illegal Aliens*; 35A = Drug/Narcotic Violations; 35B = Drug Equipment Violations; 39C = Gambling Equipment Violations; 370 = Pornography/Obscene Material; 49A = Harboring Escapee/Concealing Arrest*; 520 = Weapon Law Violations; 521 = Violation of National Firearms Act of 1934*; 522 = Weapons of Mass Destruction*; 526 = Explosives*; 58A = Import Violations*; 58B = Export Violations*; 61A = Federal Liquor Violations*; 61B = Federal Tobacco Violations*; 620 = Wildlife Trafficking*; 720 = Animal Cruelty. (* = offenses for federal and tribal agency reporting only.)
- Up to three types of activity may be entered for each of these offenses.
- Values A, F, I and S are marked "(Only 720)": they apply only to 720 = Animal Cruelty.
- Criminal activity values listed without further definition: B = Buying/Receiving; D = Distributing/Selling; E = Exploiting Children; O = Operating/Promoting/Assisting; P = Possessing/Concealing; T = Transporting/Transmitting/Importing; U = Using/Consuming.
- Lawful hunting is not animal cruelty; no offense is reported (see the examples).

**Entry guidance (gang information):**
- The element also describes the type, or lack of presence, of an offender's gang activity for incidents involving these offenses: 09A = Murder and Nonnegligent Manslaughter; 09B = Negligent Manslaughter; 100 = Kidnapping/Abduction; 120 = Robbery; 11A = Rape; 11B = Sodomy; 11C = Sexual Assault With An Object; 11D = Criminal Sexual Contact; 13A = Aggravated Assault; 13B = Simple Assault; 13C = Intimidation.
- Up to two gang information codes may be entered for each of these offenses.
- N = None/Unknown is marked "(Mutually Exclusive)": it is not entered together with G or J.
- For NIBRS reporting purposes, a gang is "an ongoing organization, association, or group of three or more persons who have a common interest and/or activity characterized by the commission of or involvement in a pattern of criminal or delinquent conduct."
- If gang involvement is established, use the predominant age of the associated gang's membership (and not the offender's age) to decide between J = Juvenile Gang and G = Other Gang.

**Value definitions (criminal activity):**

| Code | Value | Manual's definition or clarification |
|---|---|---|
| A | Simple/Gross Neglect | "unintentionally, intentionally, or knowingly failing to provide food, water, shelter, veterinary care, hoarding, etc." Only for 720 = Animal Cruelty. |
| C | Cultivating/Manufacturing/Publishing | "i.e., production of any type" |
| F | Organized Abuse | "Dog Fighting and Cock Fighting". Only for 720 = Animal Cruelty. |
| I | Intentional Abuse or Torture | "tormenting, mutilating, maiming, poisoning, or abandonment". Only for 720 = Animal Cruelty. |
| S | Animal Sexual Abuse | "Bestiality". Only for 720 = Animal Cruelty. |

**Value definitions (gang information):**

| Code | Value | Manual's definition or clarification |
|---|---|---|
| G | Other Gang | "membership is predominantly 18 years of age or older". "Other Gang refers to persons associated with the world of criminal gangs and organized crime commonly related to widespread criminal activities coordinated and controlled through a central syndicate and who rely on their unlawful activities for income; they traditionally extort money from businesses by intimidation, violence, or other illegal methods." |
| J | Juvenile Gang | "membership is predominantly juvenile [under 18 years of age]". "Juvenile Gang refers to a group of persons who go about together or act in concert, especially for antisocial or criminal purposes; typically, adolescent members have common identifying signs and symbols, such as hand signals and distinctive colors; they are also known as street gangs." |
| N | None/Unknown | Mutually exclusive with G and J. |

**Examples:**
- Offenders published and sold pornographic photographs of children: because up to three types may be entered, enter C = Cultivating/Manufacturing/Publishing, D = Distributing/Selling, and E = Exploiting Children.
- An owner left her dog outside daily in extreme heat without food or water and was arrested for Animal Cruelty: 720 = Animal Cruelty with A = Simple/Gross Neglect.
- A person shooting squirrels in season, with a valid hunting license and breaking no other laws: "The act of hunting is not considered to be animal cruelty, therefore no offense should be reported, provided the hunting location is legal."
- Officers served a warrant on a weekly dog-fighting contest and made numerous arrests: for 720 = Animal Cruelty enter both F = Organized Abuse and I = Intentional Abuse or Torture.
- Three males aged 16, 17 and 17, each with an identical tattoo commonly associated with a local gang, stopped two 19-year-old bicyclists and one attacked them: enter J = Juvenile Gang.

## Data Element 13 (Type Weapon/Force Involved)

**Purpose:** Indicates the types of weapons or force used by the offender.

**Entry guidance:**
- Up to three types may be entered, for incidents involving these offenses: 09A = Murder and Nonnegligent Manslaughter; 09B = Negligent Manslaughter; 09C = Justifiable Homicide; 100 = Kidnapping/Abduction; 11A = Rape; 11B = Sodomy; 11C = Sexual Assault With An Object; 11D = Criminal Sexual Contact; 120 = Robbery; 13A = Aggravated Assault; 13B = Simple Assault; 210 = Extortion/Blackmail; 520 = Weapon Law Violations; 521 = Violation of National Firearm Act of 1934*; 522 = Weapons of Mass Destruction*; 526 = Explosives*; 64A = Human Trafficking, Commercial Sex Acts; 64B = Human Trafficking, Involuntary Servitude. (* = offenses for federal and tribal agency reporting only.)
- Select the most specific weapon type listed, e.g., report a revolver as Handgun rather than Firearm.
- If a weapon could be employed in several ways, choose the weapon type that indicates how it was used. For example, a bottle used in a murder is Blunt Object if the victim was beaten, or Knife/Cutting Instrument if the offender cut or stabbed the victim with it.
- Automatic firearm: "any firearm that shoots, or is designed to shoot, more than one shot at a time by a single pull of the trigger without manual reloading." If the weapon was an automatic firearm, add an A as a suffix to its weapon data value, e.g., 13A = Automatic Rifle. "Do NOT include semi-automatic as an automatic weapon."
- The manual says "/Vessel" "will be added to the end of data value 35 = Motor Vehicle" as a result of the APB recommendation to collect Vehicular Manslaughter offenses as Negligent Manslaughter; its own value list already prints 35 = Motor Vehicle/Vessel.
- 99 = None is marked "(Mutually Exclusive)": it is not entered together with another value.
- Values listed without further definition: 11 = Firearm; 12 = Handgun; 13 = Rifle; 14 = Shotgun; 15 = Other Firearm; 50 = Poison; 60 = Explosives; 65 = Fire/Incendiary Device; 70 = Drugs/Narcotics/Sleeping Pills; 85 = Asphyxiation; 95 = Unknown.

**Changed in 2025.0:** Value 90 = Other now also includes deadly, dangerous, communicable diseases.

**Value definitions:**

| Code | Value | Manual's definition or clarification |
|---|---|---|
| 20 | Knife/Cutting Instrument | "knives, razors, hatchets, axes, cleavers, scissors, glass, broken bottles, ice picks, etc." |
| 30 | Blunt Object | "baseball bats, butt of handgun, clubs, bricks, jack handles, tire irons, bottles, etc." |
| 35 | Motor Vehicle/Vessel | "/Vessel" was added to the value name as a result of the APB recommendation to collect Vehicular Manslaughter offenses as Negligent Manslaughter. The manual's example applies the value to a fatal boat collision. |
| 40 | Personal Weapons | "hands, fist, feet, arms, teeth, etc." |
| 90 | Other | "BB guns, pellet guns, Tasers, pepper spray, stun guns, etc." (and see the 2025.0 change above) |
| 99 | None | Mutually exclusive. |

**Examples:**
- Three robbers held up a bank; one brandished a revolver, the second had a sawed-off shotgun and the third an automatic machine gun: 12 = Handgun, 14 = Shotgun, and 15A = Automatic Other Firearm.
- An intoxicated boat driver struck another boat and a passenger in the other boat died; the driver was charged with Negligent Manslaughter: 35 = Motor Vehicle/Vessel.

## Data Element 14 (Type Property Loss/Etc.)

**Purpose:** Describes the type(s) of property loss, recovery, seizure, etc., that occurred in an incident.

**Entry guidance:**
- Report separate property information for each type of loss/etc. when the incident involved Kidnapping/Abduction, Crimes Against Property, Drug/Narcotic Offenses, and Gambling Offenses.
- Enter one value for each type of property loss.
- An agency should report property stolen in its jurisdiction only.
- Only the agency that reported the property stolen can report the property recovered, even if another jurisdiction recovered the property.
- Values listed without further definition: 3 = Counterfeited/Forged; 4 = Destroyed/Damaged/Vandalized.

**Value definitions:**

| Code | Value | Manual's definition or clarification |
|---|---|---|
| 1 | None | From the manual's examples: for Arson, an attempt with no property burned; for Burglary, an attempted burglary or the structure was entered but no property was taken. |
| 2 | Burned | "includes damage caused in fighting the fire" |
| 5 | Recovered | "to impound property that was previously stolen" |
| 6 | Seized | "to impound property that was not previously stolen" |
| 7 | Stolen/Etc. | "includes bribed, defrauded, embezzled, extorted, ransomed, robbed, etc." |
| 8 | Unknown | From the manual's examples: for Arson, not known whether property burned; for Burglary, not known whether property was taken. |

**Examples:**
- For Arson the entries could be 1 = None, 2 = Burned, or 8 = Unknown. For Burglary the entries could be 1 = None, 7 = Stolen/Etc., 5 = Recovered (stolen property was recovered), or 8 = Unknown. If the same incident involved both Arson and Burglary, both sets of choices apply depending on the circumstances.

## Data Element 15 (Property Description)

**Purpose:** Describes the property that was burned, counterfeited/forged, destroyed/damaged/vandalized, recovered, seized, stolen, bribed, defrauded, embezzled, extorted, ransomed, robbed, etc., as a result of the incident.

**Entry guidance:**
- Up to ten property descriptions may be reported per type of property loss/etc.
- If more than ten types of property are involved, specify the nine most valuable with property description codes and combine the remaining properties under 77 = Other.
- There may be more than one possible choice to describe property. Personnel "should use their best judgment in reporting the property description after investigating the crime and considering the circumstances surrounding the crime and the use of the property during the commission of the crime."
- Where a description says to use a more specific data value whenever possible (19 = Merchandise, 23 = Office-type Equipment, 46 = Collections/Collectibles), prefer the specific value.
- 88 = Pending Inventory is an interim entry: update the property information with entries describing the actual property once the results of the inventory are determined.

**Value definitions:** (third column is the manual's "Data Value Includes" text and notes; trademark symbols omitted)

| Code | Value | Manual's definition or clarification |
|---|---|---|
| 01 | Aircraft | machines or devices capable of atmospheric flight; airplanes, helicopters, dirigibles, gliders, ultra-lights, hot air balloons, blimps, etc. Note: does not include toy planes; classify these as 19 = Merchandise or 77 = Other, as appropriate. |
| 02 | Alcohol | any intoxicating liquors containing alcohol used for human consumption; alcoholic beverages, i.e., beer, wine, and liquor. Note: denatured alcohol may be classified as either 45 = Chemicals or 64 = Fuel depending on how it was used in the incident. Classify rubbing alcohol as 08 = Consumable Goods. |
| 03 | Automobiles | any passenger vehicles designed for operation on ordinary roads and typically having four wheels and a motor with the primary purpose of transporting people other than public transportation; sedans, taxicabs, minivans, sport-utility vehicles, limousines, and other similar motor vehicles |
| 04 | Bicycles | vehicles usually propelled by pedals, connected to the wheel by a chain, and have handlebars for steering and a saddle-like seat; tandem bicycles, unicycles, and tricycles |
| 05 | Buses | motor vehicles specifically designed, but not necessarily used, to transport groups of people on a commercial basis; trolleys, school/coach/tourist/double-decker buses, commercial vans, etc. |
| 06 | Clothes/Furs | garments for the body, articles of dress, wearing apparel for human use; accessories such as belts, shoes, scarves, ties, etc.; eyewear/glasses, hearing aids, etc. |
| 07 | Computer Hardware/Software | electrical components making up a computer system, written programs/procedures/rules/associated documentation pertaining to the operation of a computer system stored in read/write memory; computers, printers, storage media, video games, software packages, video consoles such as Wii, PlayStation, and Xbox |
| 08 | Consumable Goods | expendable items used by humans for nutrition, enjoyment, or hygiene; food, non-alcoholic beverages, grooming products, cigarettes, firewood, etc. |
| 09 | Credit/Debit Cards | cards and/or the account number associated with the cards that function like a check and through which payments or credit for purchases or services are made electronically to the bank accounts of participating establishments directly from the cardholders' accounts; automated teller machine (ATM) cards, electronic benefit transfer (EBT) cards. Note: does not include gift cards; classify these as 77 = Other. |
| 10 | Drugs/Narcotics | substances such as narcotics or hallucinogens that affect the central nervous system causing changes in behavior and often addiction; prescription, over-the-counter, legal, and illegal drugs |
| 11 | Drug/Narcotic Equipment | unlawful articles, items, products, etc. used to prepare and consume drugs or narcotics; glass pipes, bongs, pop cans, methamphetamine (meth) labs, etc. |
| 12 | Farm Equipment | any kind of machinery used on a farm to conduct farming; tractors, combines, etc. |
| 13 | Firearms | weapons that fire a projectile by force of an explosion; handguns, rifles, shotguns, assault rifles, semiautomatics, homemade guns, flare guns, etc. Note: does not include "BB," pellet, or gas-powered guns; classify these as 80 = Weapons - Other. |
| 14 | Gambling Equipment | any equipment or devices used to produce, manufacture, or perpetrate gambling; slot machines, keno, card tables, poker chips, bingo, raffles, lottery tickets, etc. |
| 15 | Heavy Construction/Industrial Equipment | large-scale equipment used in the construction of buildings, roads, etc.; cranes, bulldozers, steamrollers, oil-drilling rigs, backhoes, excavators, etc. |
| 16 | Household Goods | items normally used to furnish a residence; furniture, appliances, utensils, air conditioning/heating equipment, mailboxes, household lighting, etc. Note: does not include radios, televisions, digital video disc (DVD) or compact disc (CD) players, etc.; classify these as 26 = Radios/TVs/VCRs/DVD Players and the media for such devices as 27 = Recordings - Audio/Visual. |
| 17 | Jewelry/Precious Metals/Gems | articles made of gold, silver, precious stones, etc. used for personal adornment; bracelets, necklaces, rings, watches, platinum, loose gems, etc. |
| 18 | Livestock | domesticated animals raised for home use or profit; cattle, chickens, hogs, horses, sheep, bees, household pets such as dogs and cats if commercially raised for profit, animals raised and/or used for illegal gambling, e.g., dogs, roosters, etc. |
| 19 | Merchandise | items or goods which are exposed or held for sale. Note: use a more specific data value whenever possible. |
| 20 | Money | any circulating medium of exchange, legal tender, currency; coins, paper money, demand deposits, etc.; counterfeited currency |
| 21 | Negotiable Instruments | documents, other than currency, that are payable without restriction; an unconditional promise or order of payment to a holder upon issue, possession, on demand, or at a specific time; endorsed checks (including forged checks that have been endorsed), endorsed money orders, endorsed traveler's checks, bearer checks, and bearer bonds |
| 22 | Non-Negotiable Instruments | documents requiring further action to become negotiable; unendorsed checks, money orders, traveler's checks, stocks, bonds, blank checks, etc. |
| 23 | Office-type Equipment | items normally used in an office or business setting; calculators, cash registers, copying machines, facsimile machines, shredders, etc. Note: use a more specific data value whenever possible. |
| 24 | Other Motor Vehicles | motorized vehicles that do not fit the definition of automobile, bus, truck, or recreational vehicle; motorcycles, motor scooters, trail bikes, mopeds, snowmobiles, motorized golf carts, motorized wheelchairs, all-terrain vehicles, go-carts, Segways, etc. |
| 25 | Purses/Handbags/Wallets | bags or pouches used for carrying articles such as money, credit/debit cards, keys, photographs, and other miscellaneous items; briefcases, fanny packs, and backpacks when used as a purse or wallet |
| 26 | Radios/TVs/VCRs/DVD Players | items used to transmit audible signals and visual images of moving and stationary objects; high fidelity and stereo equipment, CD players, MP3 players, cable boxes, etc. Note: does not include radios/stereos installed in vehicles; classify these as 38 = Vehicle Parts/Accessories. |
| 27 | Recordings - Audio/Visual | phonograph records or blank or recorded tapes or discs upon which the user records sound and/or visual images; compact discs (CDs), digital video discs (DVDs), cassettes, VHS tapes, etc. |
| 28 | Recreational Vehicles | motor vehicles that are specifically designed, but not necessarily used, to transport people and also provide them temporary lodging for recreational purposes; motor homes |
| 29 | Structures - Single Occupancy Dwellings | buildings occupied by single families, individuals, or housemates, commonly referred to as houses, mobile homes, townhouses, duplexes, etc. |
| 30 | Structures - Other Dwellings | any other residential dwellings not meeting the definition of 29 = Structures - Single Occupancy Dwellings; apartments, tenements, flats, boarding houses, dormitories; temporary living quarters such as hotels, motels, inns, bed and breakfasts |
| 31 | Structures - Other Commercial/Business | buildings designated for or occupied by enterprises engaged in the buying and selling of commodities or services, commercial trade, or forms of gainful activity that have the objective of supplying commodities; stores, office buildings, restaurants, etc. |
| 32 | Structures - Industrial/Manufacturing | buildings designated for or occupied by enterprises engaged in the production or distribution of goods, refined and unrefined, for use by industry; factories, plants, assembly lines, etc. |
| 33 | Structures - Public/Community | buildings used by a group of people for social/cultural/group/recreational activities, common interests, classes, etc.; colleges, hospitals, jails, libraries, meeting halls, passenger terminals, religious buildings, schools, sports arenas, etc. |
| 34 | Structures - Storage | buildings used for storing goods, belongings, merchandise, etc.; barns, garages, storehouses, warehouses, sheds, etc. |
| 35 | Structures - Other | any other types of structures not fitting the descriptions of the previous types of structures listed (in data values 29 through 34); outbuildings, monuments, buildings under constructions, etc. |
| 36 | Tools | hand-held implements that are used in accomplishing work; hand and power tools |
| 37 | Trucks | motor vehicles which are specifically designed, but not necessarily used, to transport cargo on a commercial basis, or vehicles designed for transporting loads |
| 38 | Vehicle Parts/Accessories | items attached to the inside or outside of a vehicle; motor vehicle batteries, engines, transmissions, heaters, hubcaps, tires, radios, CD/DVD players, automotive global positioning system (GPS) navigation systems, Radar Device, etc. |
| 39 | Watercraft | vehicles used in the water, propelled by a motor, paddle, or sail; motorboats, sailboats, canoes, fishing boats, jet skis, etc. |
| 41 | Aircraft Parts/Accessories | parts or accessories of an aircraft, whether inside or outside. Note: does not include aircrafts that are intact or model/toy planes; classify complete aircraft as 01 = Aircraft and model/toy planes as 77 = Other. |
| 42 | Artistic Supplies/Accessories | items or equipment used to create or maintain paintings, sculptures, crafts, etc.; frames, oil paints, clay |
| 43 | Building Materials | items used to construct buildings; lumber, concrete, gravel, drywall, bricks, plumbing supplies, uninstalled windows, uninstalled doors, etc. Note: does not include items stolen from a completed building. Classify copper wire, aluminum, etc., as 71 = Metals, Non-Precious. |
| 44 | Camping/Hunting/Fishing Equipment/Supplies | items, tools, or objects used for recreational camping, hunting, or fishing; tents, camp stoves, fishing poles, sleeping bags, etc. Note: classify rifles, pistols, and shotguns as 13 = Firearms. |
| 45 | Chemicals | substances with distinct molecular compositions that are produced by or used in chemical processes; herbicides, paint thinner, insecticides, industrial or household products, solvents, fertilizers, lime, mineral oil, antifreeze, etc. Note: classify chemicals used in conjunction with illegal drug activity as 10 = Drugs/Narcotics or 11 = Drug/Narcotic Equipment, as appropriate. |
| 46 | Collections/Collectibles | objects that are collected because they arouse interest due to being novel, rare, bizarre, or valuable; art objects, stamp/baseball/comic book collections. Note: use a more specific data value whenever possible. For example, a collection of old guns should be classified as 13 = Firearms. |
| 47 | Crops | cultivated plants or agricultural produce grown for commercial, human, or livestock consumption and use that is usually sold in bulk; grains, fruits, vegetables, tobacco, cotton. Note: does not include crops that yield illegal substances. Classify crops used in conjunction with illegal drug activity as 10 = Drugs/Narcotics or 11 = Drug/Narcotic Equipment, as appropriate. |
| 48 | Documents/Personal or Business | includes affidavits, applications, certificates, credit card documents, savings account books, titles, deposit slips, pawn shop slips, patents, blueprints, bids, proposals, personal files, and U.S. mail. Note: does not include identity documents (65 = Identity Documents). |
| 49 | Explosives | devices that explode or cause an explosion; bombs, dynamite, Molotov cocktails, fireworks, ammunition, etc. |
| 59 | Firearm Accessories | items used in conjunction with a firearm to improve ease of use or maintenance; gun belts, cases, cleaning tools/equipment, targets, aftermarket stocks, laser sights, rifle/spotting/handgun scopes |
| 64 | Fuel | products used to produce energy; coal, gasoline, diesel, biodiesel, natural gas, oil |
| 65 | Identity Documents | formal documents and/or their numbers that provide proof pertaining to a specific individual's identity; passports, visas, driver's licenses, Social Security cards, alien registration cards, voter registration cards, etc. |
| 66 | Identity - Intangible | sets of characteristics or behavioral or personal traits by which an entity or person is recognized or known; damaged reputation, disclosed confidential information, etc. |
| 67 | Law Enforcement Equipment | anything specifically used by LE personnel during the performance of their official duties; vests, uniforms, handcuffs, flashlights, nightsticks, badges, etc.; canines (K-9s), horses, Tasers, etc. Note: does not include firearms. Classify firearms as 13 = Firearms and select the most appropriate motor vehicle or other mobile property data value when applicable, e.g., 01 = Aircraft, 39 = Watercraft, 24 = Other Motor Vehicles. |
| 68 | Lawn/Yard/Garden Equipment | equipment used for maintaining and decorating lawns and yards; mowers, line trimmers, tools, tillers, etc. Note: does not include plants, trees, fountains, bird baths, etc. |
| 69 | Logging Equipment | equipment specifically used by logging industry personnel during the performance of their duties; choker cables, binders, blocks, etc. |
| 70 | Medical/Medical Lab Equipment | equipment specifically used in the medical field; X-ray machines, testing equipment, MRI (magnetic resonance imaging) machines, ultrasound machines, wheelchairs, stethoscopes, etc. |
| 71 | Metals, Non-Precious | base metals or alloys possessing luster, malleability, ductility, and conductivity of electricity and heat; ferrous and non-ferrous metals such as iron, steel, tin, aluminum, copper, brass, copper wire, copper pipe, etc. |
| 72 | Musical Instruments | instruments relating to or capable of producing music; percussion, brass, woodwind, and string instruments, etc.; guitar strings, picks, drum sticks, etc. |
| 73 | Pets | animals kept for pleasure or companionship, other than livestock; cats, dogs, household birds, fish, rodents, reptiles, and exotic animals raised as pets and not for profit |
| 74 | Photographic/Optical Equipment | equipment used to take photographs and/or relating to the science of optics or optical equipment; cameras, camcorders, telescopes, lenses, prisms, optical scanners, binoculars, monoculars, etc. Note: does not include camera phones; classify these as 75 = Portable Electronic Communications. |
| 75 | Portable Electronic Communications | electronic devices used to communicate audible or visual messages; cell phones, camera phones, pagers, personal digital assistants (PDAs), BlackBerrys, Gameboy, iPads, iPods, Kindles, Nooks, etc. |
| 76 | Recreational/Sports Equipment | equipment and materials used for recreational purposes, or during sports activities; skis, balls, gloves, weights, nets, bats, rackets, team uniforms, etc. |
| 77 | Other | all other property not fitting the specific descriptions of the data values identified |
| 78 | Trailers | transportation devices designed to be hauled by a motor vehicle; truck trailers, semi-trailers, utility trailers, farm trailers, etc. |
| 79 | Watercraft Equipment/Parts/Accessories | watercraft equipment or accessories that are used for the crafts' maintenance or operation; buoys, life preservers, paddles, sails. Note: does not include accessories for water sports; classify these as 76 = Recreational/Sports Equipment. |
| 80 | Weapons - Other | weapons not classified under other categories; knives, swords, nunchakus, brass knuckles, crossbows, bows and arrows, pepper spray, Tasers, sling shots, "BB" guns, pellet guns, gas-powered guns, paintball guns, etc. |
| 88 | Pending Inventory | items whose property description is unknown until the LEA conducts an inventory |

**Examples:**
- Full-size vans (regular or extended wheelbase) may be 05 = Buses, 28 = Recreational Vehicles, or 37 = Trucks depending on configuration: vans with rows of seats (05), custom vans with temporary lodging accommodations (28), or work vans with primarily cargo areas (37).
- A house was destroyed by arson while the homeowners were away overseas, making it impossible to determine the property loss until their return: enter 88 = Pending Inventory, then update with the type(s) of burned property once the inventory results are known.
- A burglary took (1) a $10,000 stamp collection, (2) $5,000 of jewelry, (3) an $1,800 personal computer, (4) $1,500 of clothes, (5) $800 of silverware, (6) a $650 TV, (7) $450 of stereo equipment, (8) a $400 microwave oven, (9) $350 cash, (10) a $250 copier, (11) a $150 shotgun, (12) a $100 bicycle, (13) two credit cards (no value), and (14) ten blank personal checks (no value). Code the stamp collection 46; the jewelry and silverware 17; the computer 07; the clothes 06; the TV and stereo equipment 26; the microwave 16; the cash 20; the copier 23; the shotgun 13. Because more than ten items were taken, the bicycle, the two credit cards and the ten blank checks are combined under 77 = Other. (In the manual's coding the jewelry and silverware share code 17 and the TV and stereo equipment share code 26, giving nine specific codes plus 77.)

## Data Element 16 (Value of Property)

**Purpose:** The total dollar value, in whole dollars, of the property burned (including damage caused in fighting the fire), counterfeited, destroyed/damaged/vandalized, recovered, seized, stolen, etc., as a result of an incident.

**Entry guidance:**
- Up to ten values may be entered, matching the up to ten property descriptions (Data Element 15) associated with each Property Segment (i.e., each type of property loss/etc.) in the incident.
- If more than ten types of property are involved, enter the values of the nine most valuable coded properties; then combine the total value of the remaining properties coded 77 = Other in Data Element 15 and enter that.
- If the value of a property is unknown, enter one dollar ($1), "which means unknown."
- Valid values are 1 - 999,999,999; 1 = Unknown is entered as 000000001.
- Report only the value of property stolen in the agency's own jurisdiction. The agency that originally reported the property stolen reports the value of the property as recovered, regardless of whether another agency recovered it. This applies to all stolen property, including motor vehicles. (The manual notes some agencies find it valuable to keep separate records of property they recover for other jurisdictions.)
- Seized drugs in a drug case: report no value. When the offense is 35A = Drug/Narcotic Violations, enter 6 = Seized in Data Element 14 and 10 = Drugs/Narcotics in Data Element 15, enter no value here, and use Data Elements 20, 21 and 22 instead to report the estimated quantity.
- Drugs or narcotics involved in other types of crime (e.g., stolen through burglary, robbery, theft, etc., or destroyed by arson): enter their value in this element and leave Data Elements 20, 21 and 22 blank.

**Guidelines for property valuation** (the manual's nine suggested guidelines):
1. Round values to the nearest whole dollar.
2. Use the fair market value for articles subject to depreciation because of wear and tear, age, or other factors causing the value to decrease with use.
3. Use the victim's valuation (in most instances) of items such as jewelry, watches, and other similar goods that decrease in value slightly or not at all with use or age.
4. Use replacement cost or actual cash cost to the victim for new or almost new clothes, auto accessories, bicycles, etc.
5. Use the current market price at the time of the theft, seizure, etc. for negotiable instruments such as bonds payable to the bearer, etc.
6. Score the theft of non-negotiable instruments such as traveler's checks, personal checks, money orders, stocks, bonds, food stamps, etc., but do not record a value.
7. Use the cost to the merchant (wholesale cost) of goods recovered, seized, stolen, etc., from retail establishments, warehouses, etc.: "the dollar value representing the actual cash loss to the victim without any markup or profit added."
8. When the victim obviously exaggerates the value of stolen/destroyed/damaged property for insurance or other purposes, use common sense and good judgment to determine the value reported.
9. The condition of property is often different at recovery than when stolen. Use the market value at the time of recovery even though it is less than the value reported at the time of the theft. If the value has increased by the time the property is recovered, the recovery value should not exceed its initial stolen value. "Hair-splitting refinements are unnecessary."

Note: agencies may use any type of resource to determine the value of property, including the Internet, Craigslist, eBay, Kelley Blue Book, etc.

**Examples:**
- Two bicycles belonging to two victims were stolen at the same time and place, one worth $300 and the other $150: enter 04 = Bicycles in Data Element 15 and the total value, 450, in Data Element 16.
- For the 14-item burglary under Data Element 15: $10,000 for 46 (stamp collection); $5,800 for 17 (jewelry and silverware); $1,800 for 07; $1,500 for 06; $1,100 for 26 (TV and stereo equipment); $400 for 16; $350 for 20; $250 for 23; $150 for 13; and the combined value of the bicycle, two credit cards and ten blank checks ($100) under 77 = Other.

## Data Element 17 (Date Recovered)

**Purpose:** The year, month, and day on which an agency recovered property previously stolen in its jurisdiction.

**Entry guidance:**
- Used only if 5 = Recovered is entered in Data Element 14 (Type Property Loss/Etc.).
- If the recovery date is unknown, enter the date of the report.
- Up to ten dates of recovery may be reported, matching each of the up to ten property descriptions associated with each type of property loss/etc. in the incident.
- If there is more than one date of recovery for the same Property Description, report the earliest date.
- Report recovered property only if the agency also first reported the property stolen.

**Examples:**
- A thief stole three cars from a used car lot on March 28, 2018. One was recovered on April 1, 2018 and a second on April 24, 2018: the date reported is 20180401.

## Data Element 18 (Number of Stolen Motor Vehicles)

**Purpose:** The number of motor vehicles stolen in a Motor Vehicle Theft incident.

**Entry guidance:**
- Used only if the offense is 240 = Motor Vehicle Theft, 7 = Stolen was entered in Data Element 14, and 03 = Automobiles, 05 = Buses, 24 = Other Motor Vehicles, 28 = Recreational Vehicles, or 37 = Trucks was entered in Data Element 15.
- If the number of vehicles stolen is unknown, enter 00 = Unknown.
- Do not report motor vehicles taken as the proceeds of other offenses (e.g., Burglary, Fraud, Embezzlement, etc.).
- Up to 99 vehicles stolen may be reported per incident.

## Data Element 19 (Number of Recovered Motor Vehicles)

**Purpose:** Indicates how many motor vehicles an agency recovered in a Motor Vehicle Theft incident.

**Entry guidance:**
- Used only if the offense is 240 = Motor Vehicle Theft, 5 = Recovered was entered in Data Element 14, and 03 = Automobiles, 05 = Buses, 24 = Other Motor Vehicles, 28 = Recreational Vehicles, or 37 = Trucks was entered in Data Element 15.
- If the number of recovered vehicles is unknown, report 00 = Unknown.
- Do not report motor vehicles recovered as the proceeds of other offenses, i.e., Burglary, Fraud, Embezzlement, etc.
- Up to 99 vehicles recovered may be reported per incident.

## Data Element 20 (Suspected Drug Type)

**Purpose:** Identifies the types of drugs or narcotics the agency seized in a drug case.

**Entry guidance:**
- Used in two instances: (1) one of the offenses in the incident was 35A = Drug/Narcotic Violations, 6 = Seized was entered in Data Element 14, and 10 = Drugs/Narcotics was entered in Data Element 15; or (2) one of the offenses is 35A = Drug/Narcotic Violations and 1 = None is entered in Data Element 14. "This applies to drugs the offenders flushed down a toilet, swallowed, or the LEA used as part of an undercover investigation."
- Up to three types of drugs or narcotics may be reported per incident.
- If more than three are involved, report the two most important (as determined by the reporting agency, taking into account the quantity, value, and deadliness of the drugs or narcotics) under their applicable drug types in Drug Type 1 and Drug Type 2, and enter the remaining drugs or narcotics as a single X = Over 3 Drug Types entry in Drug Type 3.
- Do not use this element when drugs or narcotics are found burned, stolen, etc., in connection with other offenses, such as arson, burglary/breaking and entering, or larceny/theft.
- Spice (also known as K2): only agencies in jurisdictions where possession of Spice is illegal should report offenses and/or arrests for it. Do not classify Spice as Marijuana; report it as K = Other Hallucinogens.
- Values listed without further definition: A = Crack Cocaine; C = Hashish; D = Heroin; E = Marijuana; F = Morphine; G = Opium; I = LSD; J = PCP; N = Barbiturates; U = Unknown Type Drug.

**Value definitions:**

| Code | Value | Manual's definition or clarification |
|---|---|---|
| B | Cocaine | "all forms except Crack" |
| H | Other Narcotics | "Codeine; Demerol; Dihydromorphinone or Dilaudid; Hydrocodone or Percodan; Methadone; Pentazocine; Propoxyphene or Darvon; etc." |
| K | Other Hallucinogens | "BMDA or White Acid; DMT; MDA; MDMA; Mescaline or Peyote; Psilocybin; STP; Spice; Dronabinol or Marinol; etc." Spice is "a synthetic, cannabinoid herbal substance that, when smoked, produces a Marijuana-like high"; because it has been known to cause hallucinations in some users, the Chemical Unit at the FBI Laboratory advised reporting it here rather than as Marijuana. |
| L | Amphetamines/Methamphetamines | "includes Methcathinone" |
| M | Other Stimulants | "Adipex, Fastine, and Ionamin (Derivatives of Phentermine); Benzedrine; Didrex; Khat; Bath Salts; Methylphenidate or Ritalin; Phenmetrazine or Preludin; Tenuate; etc." |
| O | Other Depressants | "Glutethimide or Doriden, Methaqualone or Quaalude, or Talwin; etc." |
| P | Other Drugs | "Antidepressants (Elavil, Triavil, Tofranil, etc.); Aromatic Hydrocarbons; Tranquilizers (Chlordiazepoxide or Librium, Diazepam or Valium, etc.); Steroids; etc." |
| X | Over 3 Drug Types | Single entry, in Drug Type 3, covering all drugs beyond the two most important when more than three types are involved. |

**Examples:**
- An agency seized (1) 1.5 kilograms of Crack, (2) 2.125 pounds of Marijuana, (3) 2.0 liquid ounces of Morphine, and (4) 500 Valium capsules: enter A = Crack Cocaine, E = Marijuana, and X = Over 3 Drug Types as a single entry for the Morphine and Valium, because more than three types of drugs were seized.

## Data Element 21 (Estimated Drug Quantity)

**Purpose:** Indicates the quantity of drugs or narcotics seized in a drug case.

**Entry guidance:**
- Used only if one of the offenses in the incident was 35A = Drug/Narcotic Violations, 6 = Seized was entered in Data Element 14, and 10 = Drugs/Narcotics was entered in Data Element 15.
- Format per the NIBRS Technical Specification: nine characters for the number of whole pounds, ounces, grams, etc., plus three more characters for the decimal amount (the quantity expressed in thousandths). The decimal is implied; do not enter a decimal point.
- Trace amounts of a drug are entered as `000000000001`.
- If the substance was sent to a laboratory for analysis and a response has not yet been received, the agency must enter 1 = None (i.e., `000000001000`) to indicate None, and must update this interim report with the true quantity once the response arrives.
- Up to three quantities may be entered, matching the up to three drug types reported in Data Element 20.
- If more than three drugs or narcotics are involved, enter the quantities of the two most important (as determined by the reporting agency, taking into account their quantity, value, and deadliness). Do not enter a quantity for the remaining drugs/narcotics coded X = Over 3 Drug Types; leave that quantity blank.
- Because of problems in determining the street value of drugs or narcotics, agencies should not report a monetary value when they seize drugs or narcotics in connection with drug or narcotic violations; to obtain some measure of the drug problem, they report the Estimated Quantity for each Drug/Narcotic Violation instead.
- Do not use this element when drugs or narcotics are found in connection with other offenses, e.g., Arson, Burglary/Breaking and Entering, Larceny-Theft.

**Examples:**
- 1.5 kilograms of Crack, 2.125 pounds of Marijuana, 2.0 liquid ounces of Morphine, and 500 Valium capsules: enter `000000001500` for the Crack and `000000002125` for the Marijuana; enter no quantities for the Morphine or Valium (they fall under X = Over 3 Drug Types).
- 15 marijuana plants and 5 pounds of Marijuana seized: enter `000000015000` for the plants and `000000005000` for the Marijuana. The last three digits of the field represent the tenths, hundredths, and thousandths to the right of the implied decimal.
- A bag of suspected-drug white powder sent to the laboratory for analysis: enter `000000001000` = None, and update the information once the analysis is complete.

## Data Element 22 (Type Drug Measurement)

**Purpose:** Indicates the type of measurement used in quantifying drugs or narcotics seized in a drug case.

**Entry guidance:**
- Used only if one of the offenses in the incident was 35A = Drug/Narcotic Violations, 6 = Seized was entered in Data Element 14, and 10 = Drugs/Narcotics was entered in Data Element 15.
- Up to three entries, and the values should be consistent with the values reported for Data Element 20 (Suspected Drug Type).
- If more than three drugs are involved, enter the measurement types of the two most important drugs or narcotics (as determined by the reporting agency, taking into account their quantity, value, and deadliness) in Measurement Type 1 and Measurement Type 2. Do not enter a measurement type for the drugs coded X = Over 3 Drug Types; leave Measurement Type 3 blank.
- If the substance was sent to a laboratory for analysis and a response has not yet been received, enter XX = Not Reported here and 1 = None in Data Element 21. When the laboratory results are received, the agency must update both Data Elements 21 and 22.
- Do not use this element when drugs or narcotics are found in connection with other offenses, e.g., Arson, Burglary/Breaking and Entering, Larceny/Theft.

**Value definitions:**

| Code | Value | Manual's definition or clarification |
|---|---|---|
| GM | Gram | Measurement group: Weight |
| KG | Kilogram | Measurement group: Weight |
| OZ | Ounce | Measurement group: Weight |
| LB | Pound | Measurement group: Weight |
| ML | Milliliter | Measurement group: Capacity |
| LT | Liter | Measurement group: Capacity |
| FO | Fluid Ounce | Measurement group: Capacity |
| GL | Gallon | Measurement group: Capacity |
| DU | Dosage Units/Items | Measurement group: Units. "Number of capsules, pills, tablets, etc." |
| NP | Number of Plants | Measurement group: Units. "e.g., Marijuana plants (bushes)" |
| XX | Not Reported | Entered while a laboratory analysis is pending (with 1 = None in Data Element 21); must be updated when results arrive. |

**Examples:**
- 1.5 kilograms of Crack, 2.125 pounds of Marijuana, 2.0 liquid ounces of Morphine, and 500 Valium capsules: enter KG = Kilogram for the Crack and LB = Pound for the Marijuana; make no entries for the Morphine or Valium.
- 15 marijuana plants and 5 pounds of Marijuana: enter NP = Number of Plants for the plants and LB = Pound for the Marijuana.
- A bag of white powder, suspected to be drugs, sent to the laboratory: enter U = Unknown for Suspected Drug Type (Data Element 20) and XX for Type Drug Measurement, pending laboratory results. <!-- VERIFY: the manual prints "XX = Type Drug Measurement pending laboratory results"; read as XX = Not Reported, source lines 5724-5725 -->

## Data Element 23 (Victim Sequence Number)

**Purpose:** Assigns each victim in an incident a sequence number.

**Entry guidance:**
- Sequence numbers run from 001 to 999. Submit separate victim information for each numbered victim (three victims are 001, 002 and 003).
- Some assault situations make it difficult to distinguish victims. "If multiple persons are involved in a dispute or disturbance and LE investigations cannot establish the aggressors from the victims, record all persons involved as both victims and offenders. (Such situations can occur with domestic disputes, barroom brawls, etc.)"

## Data Element 24 (Victim Connected to UCR Offense Code)

**Purpose:** Links each victim to the Group A offenses that were perpetrated against that victim during the incident.

**Entry guidance:**
- Link each victim to up to ten of the most serious (as determined by the reporting agency) Group A offenses perpetrated against the victim.
- Each offense may not affect every victim in an incident. For each victim, report only those offenses affecting that victim.
- Mutually exclusive offenses "are offenses that cannot occur to the same victim according to UCR Definitions." Lesser included offenses "are offenses where one offense is an element of another offense and cannot be reported as having happened to the victim along with the other offense." The manual refers to the NIBRS Technical Specification, Data Element 24, for details.

**Examples:**
- An offender robbed Victim 001 and Victim 002 and also raped Victim 001: report both 120 = Robbery and 11A = Rape for Victim 001, and only 120 = Robbery for Victim 002.

## Data Element 25 (Type of Victim)

**Purpose:** Categorizes each victim associated with a NIBRS incident.

**Entry guidance:**
- Enter only one value per victim segment.
- Values listed: B = Business; F = Financial Institution; G = Government; I = Individual; L = Law Enforcement Officer; O = Other; R = Religious Organization; S = Society/Public; U = Unknown.
- When the type of victim is L = Law Enforcement Officer, agencies must report Data Elements 25A, 25B, and, if applicable, 25C.
- Use L = Law Enforcement Officer only when an officer is the victim of a murder/nonnegligent manslaughter or an assault. For other types of crimes (such as Robbery), the victim type should be I = Individual.

**Value definitions:**

| Code | Value | Manual's definition or clarification |
|---|---|---|
| F | Financial Institution | In the manual's bank robbery example, the bank itself is the F = Financial Institution victim. |
| I | Individual | In the same example, the teller and the pistol-whipped customer are each I = Individual victims. Also used for a law enforcement officer who is the victim of a crime other than murder/nonnegligent manslaughter or assault (such as Robbery). |
| L | Law Enforcement Officer | "valid for offenses 09A, 13A, 13B, and 13C only". Requires Data Elements 25A, 25B and, if applicable, 25C. |

**Examples:**
- During a bank robbery the offender pointed a gun at a teller and demanded and received money, then pistol-whipped a customer who stood in his way: three victims, the bank (F = Financial Institution), the teller (I = Individual), and the customer (I = Individual), each coded in its own Victim Segment.

## Data Element 25A (Type of Officer Activity/Circumstance)

**Purpose:** Describes the type of activity the officer was engaged in at the time he or she was assaulted or killed in the line of duty.

**Entry guidance:**
- Data Elements 25A, 25B and 25C together report Law Enforcement Officers Killed and Assaulted (LEOKA): "line-of-duty felonious killings and assaults on sworn LEOs, who have full arrest powers." Report all assaults on officers, with or without injuries.
- In April 2015, LEOKA included special role functions in its definition: "An individual serving in the capacity of a LEO at the request of a LEA whose officers meet the current collection criteria. The individual must be under the supervision of a certified LEO from the requesting agency at the time of the incident but is not required to be in the physical presence of the officer while he or she is working an assigned duty."
- Enter only one value per victim segment.
- Values listed without further definition: 02 = Burglaries in Progress or Pursuing Burglary Suspects; 03 = Robberies in Progress or Pursuing Robbery Suspects; 04 = Attempting Other Arrests; 06 = Handling, Transporting, Custody of Prisoners; 07 = Investigating Suspicious Persons or Circumstances; 08 = Ambush, No Warning; 09 = Handling Persons with Mental Illness; 10 = Traffic Pursuits and Stops; 11 = All Other.

**Value definitions:**

| Code | Value | Manual's definition or clarification |
|---|---|---|
| 01 | Responding to Disturbance Call | "family quarrels, person with firearm, etc." |
| 05 | Civil Disorder | "riot, mass disobedience" |

## Data Element 25B (Officer Assignment Type)

**Purpose:** Specifies the officer's type of assignment at the time he/she sustained injury or died while on duty.

**Entry guidance:**
- Enter only one value per victim segment.
- Code F and codes G and H pertain to uniformed officers; codes I and J to non-uniformed officers; codes K and L to officers assaulted or killed while in other capacities, such as foot patrol or off duty.
- "The term 'assisted' refers to LE assistance only."

**Value definitions:**

| Code | Value | Manual's definition or clarification |
|---|---|---|
| F | Two-Officer Vehicle | For uniformed law enforcement officers. |
| G | One-Officer Vehicle (Alone) | For uniformed law enforcement officers. |
| H | One-Officer Vehicle (Assisted) | For uniformed law enforcement officers. |
| I | Detective or Special Assignment (Alone) | For non-uniformed officers. |
| J | Detective or Special Assignment (Assisted) | For non-uniformed officers. |
| K | Other (Alone) | For law enforcement officers serving in other capacities (foot patrol, off duty, etc.). |
| L | Other (Assisted) | For law enforcement officers serving in other capacities (foot patrol, off duty, etc.). |

**Examples:**
- A one-officer vehicle was dispatched to a crime in progress with no other units to back up the officer, and the burglar fired on the officer immediately on arrival: G = One-Officer Vehicle (Alone).
- A one-officer vehicle was dispatched to a crime in progress and another one-officer vehicle answered the call as well; the perpetrator punched one of the officers: H = One-Officer Vehicle (Assisted).

## Data Element 25C (Officer - ORI Other Jurisdiction)

**Purpose:** Identifies the ORI (the unique nine-character identifier NCIC assigns to each agency) of the officer's own agency when the officer was killed or assaulted while on duty in a jurisdiction other than his/her own.

**Entry guidance:**
- If a perpetrator killed or assaulted an officer who was on duty in a jurisdiction other than his/her own, the agency having jurisdiction where the incident occurred reports the officer killed or assaulted, and uses this element to identify the ORI of the officer's agency.
- No entry is needed if the officer is assaulted in his/her own jurisdiction.

**Examples:**
- An officer working with a state narcotics task force in a jurisdiction outside his own duty assignment was shot while serving a warrant: the covering agency (where the incident occurred) reports the incident and uses Data Element 25C.

## Data Element 26 (Age of Victim)

**Purpose:** Indicates the age or age range of an individual (person) victim in an incident when the crime occurred.

**Entry guidance:**
- Report the age at the time the crime occurred, not at the time of the report.
- An age range may be reported when the exact age is not known (e.g., 13 to 19 entered as 1319).
- When the victim is a law enforcement officer, the only valid age range is 17-98.

**Value definitions:**

| Code | Value | Manual's definition or clarification |
|---|---|---|
| 01-98 | Years Old | Age in years. |
| NN | Under 24 Hours | Victim under 24 hours old. |
| NB | 1-6 Days Old | Victim 1 to 6 days old. |
| BB | 7-364 Days Old | Victim 7 to 364 days old. |
| 99 | Over 98 Years Old | Victim over 98 years old. |
| 00 | Unknown | Age unknown. |

**Examples:**
- A 20-year-old female told police she was a victim of rape when she was 15 years old: the correct age is 15.
- A deceased male victim appeared to be a teenager: the agency could report the age as 13 to 19 (i.e., 1319).

## Data Element 27 (Sex of Victim)

**Purpose:** Indicates the gender of an individual (person) victim in an incident.

**Entry guidance:**
- Values listed in the manual: F = Female; M = Male; U = Unknown. No further guidance is given.

## Data Element 28 (Race of Victim)

**Purpose:** Indicates the race of an individual (person) victim in an incident.

**Entry guidance:**
- Values listed: W, B, I, A, P (defined below) and U = Unknown.
- "The term 'Native Hawaiian' does not include individuals who are native to the state of Hawaii simply by virtue of being born there."

**Value definitions:**

| Code | Value | Manual's definition or clarification |
|---|---|---|
| W | White | "A person having origins in any of the original peoples of Europe, the Middle East, or North Africa" |
| B | Black or African American | "A person having origins in any of the black racial groups of Africa" |
| I | American Indian or Alaska Native | "A person having origins in any of the original peoples of North and South America (including Central America) and who maintains tribal affiliation or community attachment" |
| A | Asian | "A person having origins in any of the original peoples of the Far East, Southeast Asia, the Indian subcontinent including, for example, Cambodia, China, India, Japan, Korea, Malaysia, Pakistan, the Philippine Islands, Thailand, and Vietnam" |
| P | Native Hawaiian or Other Pacific Islander | "A person having origins in any of the original peoples of Hawaii, Guam, Samoa, or other Pacific Islands, e.g., individuals who are Carolinian, Fijian, Kosraean, Melanesian, Micronesian, Northern Mariana Islander, Palauan, Papua New Guinean, Ponapean (Pohnpelan), Polynesian, Solomon Islander, Tahitian, Tarawa Islander, Tokelauan, Tongan, Trukese (Chuukese), and Yapese." |

## Data Element 29 (Ethnicity of Victim)

**Purpose:** Indicates the ethnicity of an individual (person) victim in an incident.

**Entry guidance:**
- This is an optional data element.
- Values listed: H = Hispanic or Latino; N = Not Hispanic or Latino; U = Unknown.

**Value definitions:**

| Code | Value | Manual's definition or clarification |
|---|---|---|
| H | Hispanic or Latino | "includes persons of Mexican, Puerto Rican, Cuban, Central or South American, or other Spanish culture or origin, regardless of race." |

## Data Element 30 (Resident Status of Victim)

**Purpose:** Records whether an individual victim is a resident or nonresident of the jurisdiction in which the incident occurred.

**Entry guidance:**
- This is an optional data element.
- Entered when Data Element 25 (Type of Victim) is I = Individual. If the victim is not an individual (for example, a business), do not use this element.
- Resident status "does not refer to the immigration or national citizenship status of the individual." It identifies whether individuals are residents or nonresidents of the jurisdiction in which the incident occurred, and it lets agencies with a high transient population show that their population at risk is higher than their official resident population.
- Base the determination of residency on the town, city, or community where the crime occurred rather than on the agency's broader geographical jurisdiction.
- For university/college campuses, only persons living on campus (in dormitories, etc.) are considered residents if victimized within the confines of the school property; a campus agency should report the crime.
- Values listed: N = Nonresident; R = Resident; U = Unknown.

**Value definitions:**

| Code | Value | Manual's definition or clarification |
|---|---|---|
| R | Resident | "A resident is a person who maintains his or her permanent home for legal purposes in the locality (town, city, or community) where the crime took place." |

**Examples:**
- A victim was robbed in San Diego, California, where he resides: R = Resident.
- The victim of a crime was a business: because the victim was not an individual, the element is not used.

## Data Element 31 (Aggravated Assault/Homicide Circumstances)

**Purpose:** Describes the circumstances of either an Aggravated Assault or a Homicide.

**Entry guidance:**
- Used only with 13A = Aggravated Assault and the homicide offenses 09A-09C.
- Base the selection on information known following the agency's investigation, "not decisions of a grand jury, coroner's inquest, or other agency outside LE." Always select the most appropriate circumstances as determined by investigation.
- For 13A = Aggravated Assault and 09A = Murder and Nonnegligent Manslaughter: up to two circumstances per victim segment, from 01-10. When more than two apply, report the two most descriptive.
- For 09B = Negligent Manslaughter: one circumstance per victim segment, from 30-34.
- For 09C = Justifiable Homicide: one circumstance per victim segment, 20 or 21.
- Negligent Manslaughter scope: traffic fatalities associated with driving under the influence, distracted driving (using a cell/smartphone), and reckless driving are included as negligent manslaughters. Accidental traffic fatalities, accidental deaths (not resulting from gross negligence), and deaths of persons due to their own negligence are not included. Report information regarding all other Negligent Manslaughters regardless of actions to prosecute.
- Data value 06 now represents "Domestic Violence" data, as defined under "Domestic and Family Violence" (see the table).
- Values listed without further definition: 01 = Argument; 02 = Assault on Law Enforcement Officer; 03 = Drug Dealing; 05 = Juvenile Gang; 08 = Other Felony Involved; 09 = Other Circumstances; 10 = Unknown Circumstances; 20 = Criminal Killed by Private Citizen; 21 = Criminal Killed by Police Officer.

**Value definitions:**

| Code | Value | Manual's definition or clarification |
|---|---|---|
| 04 | Gangland | "Organized Crime Involvement" |
| 06 | Domestic Violence | Domestic and Family Violence: "The use, attempted use, or threatened use of physical force or a weapon; or the use of coercion or intimidation; or committing a Crime Against Property by a current or former spouse, parent, or guardian of the victim; a person with whom the victim shares a child in common; a person who is or has been in a social relationship of a romantic or intimate nature with the victim; a person who is cohabiting with or has cohabited with the victim as a spouse, parent, or guardian; or by a person who is or has been similarly situated to a spouse, parent, or guardian of the victim." |
| 07 | Mercy Killing | "Not applicable to Aggravated Assault" |
| 30 | Child Playing With Weapon | Negligent Manslaughter only. Values 30-33 "are reserved for the use of a firearm." |
| 31 | Gun-Cleaning Accident | Negligent Manslaughter only. Reserved for the use of a firearm. |
| 32 | Hunting Accident | Negligent Manslaughter only. Reserved for the use of a firearm. |
| 33 | Other Negligent Weapon Handling | Negligent Manslaughter only. Reserved for the use of a firearm. |
| 34 | Other Negligent Killing | Negligent Manslaughter only. Used "when Negligent Manslaughter offenses are reported due to the offender driving under the influence, driving distracted while using a cell/smartphone, or driving recklessly." |

**Examples:**
- Two juvenile street gangs fought over "turf rights" to sell drugs and a member of one gang killed a member of the other. 01 = Argument, 03 = Drug Dealing and 05 = Juvenile Gang all apply, but the limit is two entries; report the two most descriptive, 03 = Drug Dealing and 05 = Juvenile Gang.
- A fugitive resisting arrest fired twice toward two police officers, who returned fire and killed him: a justifiable homicide, 21 = Criminal Killed by Police Officer.
- An ex-boyfriend, arguing with a woman at her home over her laptop, struck her with a table lamp causing severe lacerations: because the incident was domestic related and the offense was aggravated assault, enter 06 = Domestic Violence.
- A woman shot and killed a man in a convenience store after an argument and was later identified as his wife: because the incident is domestic related and the offense was murder, enter 06 = Domestic Violence.

## Data Element 32 (Additional Justifiable Homicide Circumstances)

**Purpose:** Further describes the circumstances of a Justifiable Homicide.

**Entry guidance:**
- Used when either 20 = Criminal Killed by Private Citizen or 21 = Criminal Killed by Police Officer is entered in Data Element 31.
- Enter one circumstance per victim segment. Since only one value can be reported, submit the most descriptive one.
- Values listed in the manual without further definition: A = Criminal Attacked Police Officer and That Officer Killed Criminal; B = Criminal Attacked Police Officer and Criminal Killed by Another Police Officer; C = Criminal Attacked a Civilian; D = Criminal Attempted Flight From a Crime; E = Criminal Killed in Commission of a Crime; F = Criminal Resisted Arrest; G = Unable to Determine/Not Enough Information.

**Examples:**
- In the Data Element 31 example of the fugitive who resisted arrest, fired at two officers and was killed by their return fire (21 = Criminal Killed by Police Officer), the most descriptive additional circumstance is A = Criminal Attacked Police Officer and That Officer Killed Criminal.

## Data Element 33 (Type Injury)

**Purpose:** Describes the type of bodily injury the victim suffered.

**Entry guidance:**
- Used when Data Element 25 (Type of Victim) is I = Individual and Data Element 6 (UCR Offense Code) is one or more of: 100 = Kidnapping/Abduction; 11A = Rape; 11B = Sodomy; 11C = Sexual Assault With An Object; 11D = Criminal Sexual Contact; 120 = Robbery; 13A = Aggravated Assault; 13B = Simple Assault; 210 = Extortion/Blackmail; 64A = Human Trafficking, Commercial Sex Acts; 64B = Human Trafficking, Involuntary Servitude.
- Up to five injury types may be entered per victim.
- If the victim suffered no physical injury, enter N = None.
- Values listed in the manual without further definition: N = None; B = Apparent Broken Bones; I = Possible Internal Injury; L = Severe Laceration; M = Apparent Minor Injury; O = Other Major Injury; T = Loss of Teeth; U = Unconsciousness.

**Changed in 2025.0:** The specification added G = Gunshot Wound. The 2023.0 manual predates this value and gives no guidance for it.

**Examples:**
- The offender assaulted the victim with a tire iron, breaking the victim's arm and making a three-inch long and one-inch deep cut on his back: B = Apparent Broken Bones and L = Severe Laceration.
- A respected religious figure was blackmailed regarding his sexual activities and suffered no physical injury: N = None.

## Data Element 34 (Offender Number to be Related)

**Purpose:** Carries the Offender Sequence Number (Data Element 36) of each offender whose relationship to the victim is identified in Data Element 35 (Relationship of Victim to Offender).

**Entry guidance:**
- Valid values 01-99; 00 = Unknown Offender. Enter 00 when Data Element 36 (Offender Sequence Number) is 00 = Unknown Offender.
- When more than ten offenders are identified, enter the ten most closely related to the victim.
- Mandatory when one of the offenses entered in Data Element 24 (Victim Connected to UCR Offense Code) is a Crime Against Person or a Crime Against Property (in the case of Robbery), when Data Element 25 (Type of Victim) is I = Individual or L = Law Enforcement.
- Reporting the relationship of victim to offender for Crime Against Property offenses is optional for victims of I = Individual, other than 120 = Robbery.
- Offenses the manual lists for this element: 09A = Murder and Nonnegligent Manslaughter; 09B = Negligent Manslaughter; 09C = Justifiable Homicide (Not a Crime); 100 = Kidnapping/Abduction; 11A = Rape; 11B = Sodomy; 11C = Sexual Assault With An Object; 11D = Criminal Sexual Contact; 120 = Robbery; 13A = Aggravated Assault; 13B = Simple Assault; 13C = Intimidation; 200 = Arson; 210 = Extortion/Blackmail; 220 = Burglary/Breaking & Entering; 23A = Pocket-picking; 23B = Purse-snatching; 23C = Shoplifting; 23D = Theft From Building; 23E = Theft From Coin-Operated Machine or Device; 23F = Theft From Motor Vehicle; 23G = Theft of Motor Vehicle Parts or Accessories; 23H = All Other Larceny; 240 = Motor Vehicle Theft; 250 = Counterfeiting/Forgery; 26A = False Pretenses/Swindle/Confidence Game; 26B = Credit Card/Automated Teller Machine Fraud; 26C = Impersonation; 26D = Welfare Fraud; 26E = Wire Fraud; 26F = Identity Theft; 26G = Hacking/Computer Invasion; 270 = Embezzlement; 280 = Stolen Property Offenses; 290 = Destruction/Damage/Vandalism of Property; 36A = Incest; 36B = Statutory Rape; 510 = Bribery; 64A = Human Trafficking, Commercial Sex Acts; 64B = Human Trafficking, Involuntary Servitude. <!-- VERIFY: the manual prints this offense list directly after the "optional" note with no lead-in sentence; read as the Crime Against Person and Crime Against Property offenses to which Data Elements 34 and 35 apply, source lines 6231-6276 -->

**Examples:**
- Three offenders assaulted a victim: report three values (01, 02, 03).

## Data Element 35 (Relationship of Victim to Offender)

**Purpose:** Used along with Data Element 34 to report the relationship of the victim to the offender(s) who perpetrated a Crime Against Person or a Crime Against Property.

**Entry guidance:**
- Up to ten relationships may be entered per victim. When more than ten offenders are identified, enter the ten most closely related to the victim.
- Mandatory when one of the offenses entered in Data Element 24 is a Crime Against Person or a Crime Against Property (in the case of Robbery), when Data Element 25 (Type of Victim) is I = Individual or L = Law Enforcement.
- Reporting the relationship for Crime Against Property offenses is optional for victims of I = Individual, other than 120 = Robbery.
- The manual repeats here the same offense list printed under Data Element 34.
- Report the relationship of the victim to each offender. The codes describe what the victim was to the offender (for example, when an employee assaults his employer, the entry is ER = Victim Was Employer).
- RU = Relationship Unknown "is to be used when the relationship between the victim and offender has not been established." ST = Victim Was Stranger "is used when it is known the victim did not know the offender."
- VO = Victim Was Offender is used "when a participant in the incident was a victim and offender in the incident, such as domestic disputes where both husband and wife are charged with assault, double murders (two people kill each other), or barroom brawls where many participants are arrested."

**Changed in 2025.0:** The specification added CO = Cohabitant (non-intimate relationship), FP = Victim was Foster Parent, and FC = Victim was Foster Child. The 2023.0 manual predates these values and gives no guidance for them.

**Value definitions:** (the manual groups the values under four headings; individual clarifications are quoted where given)

| Code | Value | Manual's definition or clarification |
|---|---|---|
| SE | Victim Was Spouse | Group: Within Family |
| CS | Victim Was Common-Law Spouse | Group: Within Family |
| PA | Victim Was Parent | Group: Within Family |
| SB | Victim Was Sibling | Group: Within Family. "brother or sister" |
| CH | Victim Was Child | Group: Within Family |
| GP | Victim Was Grandparent | Group: Within Family |
| GC | Victim Was Grandchild | Group: Within Family |
| IL | Victim Was In-law | Group: Within Family |
| SP | Victim Was Stepparent | Group: Within Family |
| SC | Victim Was Stepchild | Group: Within Family |
| SS | Victim Was Stepsibling | Group: Within Family. "stepbrother or stepsister" |
| OF | Victim Was Other Family Member | Group: Within Family |
| AQ | Victim Was Acquaintance | Group: Outside Family But Known to Victim |
| FR | Victim Was Friend | Group: Outside Family But Known to Victim |
| NE | Victim Was Neighbor | Group: Outside Family But Known to Victim |
| BE | Victim Was the Baby/Child in the care of a Babysitter | Group: Outside Family But Known to Victim |
| BG | Victim Was Boyfriend/Girlfriend | Group: Outside Family But Known to Victim |
| CF | Victim Was Child of Boyfriend or Girlfriend | Group: Outside Family But Known to Victim |
| XS | Victim Was Ex-Spouse | Group: Outside Family But Known to Victim |
| XR | Ex-Relationship | Group: Outside Family But Known to Victim. "Ex-boyfriend/ex-girlfriend" |
| EE | Victim Was Employee | Group: Outside Family But Known to Victim |
| ER | Victim Was Employer | Group: Outside Family But Known to Victim |
| OK | Victim Was Otherwise Known | Group: Outside Family But Known to Victim |
| RU | Relationship Unknown | Group: Not Known By Victim. Used when the relationship between the victim and offender has not been established. |
| ST | Victim Was Stranger | Group: Not Known By Victim. Used when it is known the victim did not know the offender. |
| VO | Victim Was Offender | Group: Other. A participant in the incident was both a victim and an offender (mutual domestic assault charges, double murders, barroom brawls where many participants are arrested). |

**Examples:**
- An altercation broke out at a fraternity party and "a fraternity brother and nine acquaintances physically assaulted the victim. The LEA should enter the information for the brother and nine of the offenders who were acquaintances." <!-- VERIFY: the example does not say which relationship code applies to the "brother" (fraternity brother or sibling) or how it illustrates the ten-offender limit; quoted as printed, source lines 6408-6410 -->
- An employee assaulted his employer with his fists: ER = Victim Was Employer.
- Two unknown subjects wearing masks and gloves robbed a male and female couple, who could not identify the subjects' age, sex, and race: report RU = Relationship Unknown for the relationship of each victim to each offender.

## Data Element 36 (Offender Sequence Number)

**Purpose:** Assigns each offender in an incident a sequence number.

**Entry guidance:**
- Sequence numbers run from 01 to 99.
- If the agency knows nothing about the offender(s), report 00 = Unknown Offender.
- "If an LEA has already assigned sequence numbers because the offenders perpetrated a Crime Against Person or Robbery, the LEA must use the same numbers."

**Examples:**
- A corpse with five bullet holes was found in an abandoned warehouse, with no witnesses or suspects: 00 = Unknown Offender.
- A witness saw two offenders fleeing a Burglary but could not determine their age, sex, or race because they wore ski masks: enter offender information for both offenders, with sequence numbers 01 and 02, and report the applicable data values in Data Elements 37 (Age), 38 (Sex) and 39 (Race) for each. <!-- VERIFY: sentence is run together in the source ("for both offendersData Element 36 ... that contain 01 and 02"); read as two offender entries numbered 01 and 02, source lines 6451-6454 -->

## Data Element 37 (Age of Offender)

**Purpose:** Indicates the age or age range of an offender in an incident.

**Entry guidance:**
- 01-98 = Years Old; 99 = Over 98 Years Old; 00 = Unknown.
- An age range may be reported.

**Examples:**
- The victim or a witness reported the offender's age as between 25 and 30 years old: report 2530 (i.e., 25 to 30 years old).

## Data Element 38 (Sex of Offender)

**Purpose:** Indicates the gender of an offender in an incident.

**Entry guidance:**
- Values listed in the manual: F = Female; M = Male; U = Unknown. No further guidance is given.

## Data Element 39 (Race of Offender)

**Purpose:** Indicates the race of an offender in an incident.

**Entry guidance:**
- Values listed: W, B, I, A, P (defined below) and U = Unknown.
- "The term 'Native Hawaiian' does not include individuals who are native to the state of Hawaii simply by virtue of being born there."

**Value definitions:** (identical to the definitions under Data Element 28)

| Code | Value | Manual's definition or clarification |
|---|---|---|
| W | White | "A person having origins in any of the original peoples of Europe, the Middle East, or North Africa." |
| B | Black or African American | "A person having origins in any of the black racial groups of Africa." |
| I | American Indian or Alaska Native | "A person having origins in any of the original peoples of North and South America (including Central America) and who maintains tribal affiliation or community attachment." |
| A | Asian | "A person having origins in any of the original peoples of the Far East, Southeast Asia, the Indian subcontinent including, for example, Cambodia, China, India, Japan, Korea, Malaysia, Pakistan, the Philippine Islands, Thailand, and Vietnam." |
| P | Native Hawaiian or Other Pacific Islander | "A person having origins in any of the original peoples of Hawaii, Guam, Samoa, or other Pacific Islands, e.g., individuals who are Carolinian, Fijian, Kosraean, Melanesian, Micronesian, Northern Mariana Islander, Palauan, Papua New Guinean, Ponapean (Pohnpelan), Polynesian, Solomon Islander, Tahitian, Tarawa Islander, Tokelauan, Tongan, Trukese (Chuukese), and Yapese." |

## Data Element 39A (Ethnicity of Offender)

**Purpose:** Indicates the ethnicity of an offender in an incident.

**Entry guidance:**
- This is an optional data element.
- Values listed: H = Hispanic or Latino; N = Not Hispanic or Latino; U = Unknown.

**Value definitions:**

| Code | Value | Manual's definition or clarification |
|---|---|---|
| H | Hispanic or Latino | "includes persons of Mexican, Puerto Rican, Cuban, Central or South American, or other Spanish culture or origin, regardless of race." |

## Data Element 40 (Arrestee Sequence Number)

**Purpose:** Assigns each arrestee reported in a Group A Incident Report or Group B Arrest Report a sequence number.

**Entry guidance:**
- Sequence numbers run from 01 to 99.
- Each arrestee has a separate set of arrest information (two persons arrested in connection with a Group A offense means two sets).

## Data Element 41 (Arrest Transaction Number)

**Purpose:** The number an agency assigns to an arrest report to uniquely identify it.

**Entry guidance:**
- The number may be the incident number of the previously reported incident relating to the arrest, or a separate arrest transaction number.
- The number may be up to 12 characters in length.
- For Group B offenses, data about multiple arrestees may be reported under the same Arrest Transaction Number. The FBI uses the ORI, the Arrest Transaction Number, and the Arrestee Sequence Number to uniquely identify the arrestees.
- If arrest data are furnished to an authorized entity for research purposes, the FBI encrypts the Arrest (Transaction) Number before dissemination so the recipient cannot identify the actual case. Local and state agencies may also encrypt their Arrest (Transaction) Numbers before submitting them to the FBI.

## Data Element 42 (Arrest Date)

**Purpose:** The date (year, month, and day, YYYYMMDD) of an arrest.

**Entry guidance:**
- The manual gives no further guidance for this element.

## Data Element 43 (Type of Arrest)

**Purpose:** Indicates the type of apprehension "(at the time of initial contact with the arrestee)."

**Entry guidance:**
- Enter only one value per arrestee.

**Value definitions:**

| Code | Value | Manual's definition or clarification |
|---|---|---|
| O | On-View Arrest | "apprehension without a warrant or previous incident report" |
| S | Summoned/Cited | "not taken into custody" |
| T | Taken Into Custody | "based on a warrant and/or previously submitted incident report" |

**Examples:**
- An agency without a warrant arrested a woman soliciting for prostitution on a street corner: O = On-View Arrest.
- An officer served a man with a subpoena summoning him to appear in court: S = Summoned/Cited.
- A citizen filed a complaint; the agency investigated and, based on a warrant, took the offender into custody: T = Taken Into Custody.

## Data Element 44 (Multiple Arrestee Segments Indicator)

**Purpose:** Ensures that an arrestee is counted only once when the arrest is related to multiple incidents.

**Entry guidance:**
- Enter only one value per arrestee per incident.
- When one arrest clears several incidents, enter C = Count Arrestee for one incident and M = Multiple for all of the remaining incidents.
- If the suspect's arrest did not clear additional incidents, enter N = Not Applicable.

**Value definitions:**

| Code | Value | Manual's definition or clarification |
|---|---|---|
| C | Count Arrestee | Entered for one of the incidents the arrest relates to, so that the arrestee is counted only once. |
| M | Multiple | Entered for all of the remaining incidents related to the same arrest. |
| N | Not Applicable | The suspect's arrest did not clear additional incidents. |

**Examples:**
- After apprehending a robbery suspect, the agency learned the suspect was also responsible for five additional robberies within the jurisdiction: enter C = Count Arrestee for one robbery and M = Multiple for all of the remaining robberies.

## Data Element 45 (UCR Arrest Offense Code)

**Purpose:** Identifies the offense for which the agency arrested an offender.

**Entry guidance:**
- An offender can be arrested for any of the Group A or Group B offenses except 09C = Justifiable Homicide.
- If an arrestee is apprehended for more than one offense, the reporting agency must determine the most serious offense and enter it as the arrest offense.
- A Group B offense can be reported as the arrest offense in a Group A Incident Report, as long as the reporting agency determined that the Group B offense was the most serious arrest offense.
- Any arrest (regardless of the arrest offense reported) made in connection with a Group A incident results in its clearance.

**Examples:**
- An offender arrested for both robbery and murder: report 09A = Murder and Nonnegligent Manslaughter, the more serious offense.
- An offender was arrested for DUI (a Group B offense) and was then determined to have been involved in a previously reported Robbery: report the arrest offense for the robbery incident as 90D = Driving Under the Influence. The agency would not have to submit a Group B Arrest Report.

## Data Element 46 (Arrestee Was Armed With)

**Purpose:** Indicates whether the offender was arrested in possession of "a commonly known weapon" at the time of his or her arrest.

**Entry guidance:**
- Up to two values may be entered.
- Automatic firearm: "any firearm that shoots, or is designed to shoot, more than one shot at a time by a single pull of the trigger without manual reloading." If the weapon was an automatic firearm, report an A in the Automatic Weapon Indicator, e.g., 13A = Automatic Rifle. Do not include semi-automatic as an automatic weapon.
- The element records commonly known weapons in the arrestee's possession at the time of arrest; the examples show items the manual says not to report (a small pocket knife; a liquor bottle and a chair used while resisting arrest).
- Values listed without further definition: 12 = Handgun; 13 = Rifle; 14 = Shotgun; 15 = Other Firearm; 17 = Club/Blackjack/Brass Knuckles.

**Value definitions:**

| Code | Value | Manual's definition or clarification |
|---|---|---|
| 01 | Unarmed | Per the manual's example, also the entry when the arrestee used only items (a liquor bottle and a chair) that are not commonly known weapons. |
| 11 | Firearm | "type not stated" |
| 16 | Lethal Cutting Instrument | "e.g., switchblade knife or martial arts stars" |

**Examples:**
- A man arrested with a .357-caliber revolver and a penknife in his possession: enter 12 = Handgun. Because law enforcement does not generally consider a small pocket knife to be a weapon (unless used in that manner), it is not reported.
- A female resisted arrest using a liquor bottle and a chair as weapons before being subdued: enter 01 = Unarmed. Although she used the items as weapons, the FBI does not consider them weapons of the commonly known kind this element records. <!-- VERIFY: the manual's sentence ends "as weapons that are commonly in possession of."; read with the element's "commonly known weapon" wording, source lines 6685-6687 -->

## Data Element 47 (Age of Arrestee)

**Purpose:** Indicates the age or age range of an arrestee in an incident.

**Entry guidance:**
- 01-98 = Years Old; 99 = Over 98 Years Old; 00 = Unknown.
- An age range may be reported.

**Examples:**
- The arrestee refused to give his date of birth at the time of arrest but appeared to be between 35 and 40 years old: the agency can report either 00 = Unknown or 3540 (i.e., 35 to 40 years old).

## Data Element 48 (Sex of Arrestee)

**Purpose:** Indicates the gender of an arrestee in an incident.

**Entry guidance:**
- Values listed in the manual: F = Female; M = Male. The manual lists no Unknown value for this element.

## Data Element 49 (Race of Arrestee)

**Purpose:** Indicates the race of an arrestee in an incident.

**Entry guidance:**
- Values listed: W, B, I, A, P (defined below) and U = Unknown.
- "The term 'Native Hawaiian' does not include individuals who are native to the state of Hawaii simply by virtue of being born there."

**Value definitions:** (identical to the definitions under Data Element 28)

| Code | Value | Manual's definition or clarification |
|---|---|---|
| W | White | "A person having origins in any of the original peoples of Europe, the Middle East, or North Africa." |
| B | Black or African American | "A person having origins in any of the black racial groups of Africa." |
| I | American Indian or Alaska Native | "A person having origins in any of the original peoples of North and South America (including Central America) and who maintains tribal affiliation or community attachment." |
| A | Asian | "A person having origins in any of the original peoples of the Far East, Southeast Asia, the Indian subcontinent including, for example, Cambodia, China, India, Japan, Korea, Malaysia, Pakistan, the Philippine Islands, Thailand, and Vietnam." |
| P | Native Hawaiian or Other Pacific Islander | "A person having origins in any of the original peoples of Hawaii, Guam, Samoa, or other Pacific Islands, e.g., individuals who are Carolinian, Fijian, Kosraean, Melanesian, Micronesian, Northern Mariana Islander, Palauan, Papua New Guinean, Ponapean (Pohnpelan), Polynesian, Solomon Islander, Tahitian, Tarawa Islander, Tokelauan, Tongan, Trukese (Chuukese), and Yapese." |

## Data Element 50 (Ethnicity of Arrestee)

**Purpose:** Indicates the ethnicity of an arrestee in an incident.

**Entry guidance:**
- This is an optional data element.
- Values listed: H = Hispanic or Latino; N = Not Hispanic or Latino; U = Unknown.

**Value definitions:**

| Code | Value | Manual's definition or clarification |
|---|---|---|
| H | Hispanic or Latino | "includes persons of Mexican, Puerto Rican, Cuban, Central or South American, or other Spanish culture or origin, regardless of race." |

## Data Element 51 (Resident Status of Arrestee)

**Purpose:** Indicates whether the arrestee was a resident or nonresident of the jurisdiction in which the incident occurred.

**Entry guidance:**
- This is an optional data element.
- Resident status "does not refer to the immigration or national citizenship status of the individual." It identifies whether individuals are residents or nonresidents of the jurisdiction in which the incident occurred, and it lets agencies with a high transient population show that their population at risk is higher than their official resident population.
- Base the determination of residency on the town, city, or community where the crime occurred rather than on the agency's broader geographical jurisdiction.
- The manual repeats here the campus rule printed under Data Element 30: for university/college campuses, only persons living on campus (in dormitories, etc.) are considered residents "if victimized within the confines of the school property"; a campus agency should report the crime.
- Values listed: N = Nonresident; R = Resident; U = Unknown.

**Value definitions:**

| Code | Value | Manual's definition or clarification |
|---|---|---|
| R | Resident | "A resident is a person who maintains his or her permanent home for legal purposes in the locality (town, city, or community) where the crime took place." |

**Examples:**
- A man was arrested for a crime that occurred in Phoenix, Arizona, and maintained his legal residence in that city: R = Resident.
- The crime occurred in Washington, D.C., but the arrestee maintained his legal residence in Alexandria, Virginia: N = Nonresident.

## Data Element 52 (Disposition of Arrestee Under 18)

**Purpose:** Reports the nature of an arrestee's detention if the arrestee was 17 years of age or younger at the time of the arrest.

**Entry guidance:**
- Enter only one value per arrestee.
- For juveniles, the word arrest "is intended to mean the LE handling of those juveniles who have committed a crime and are taken into custody under such circumstances that, if the juvenile were an adult, an arrest would have been reported."
- Depending on the seriousness of the offense and the offender's prior criminal record, this may include a warning by the police with the juvenile released to parents, relatives, friends, or guardians; or referral to the probation department or some other branch of the juvenile court, to welfare agencies, to other law enforcement agencies, or, for serious offenders, to criminal or adult court by waiver of juvenile court.
- Include not only arrests in the usual sense but any situation where the agency handles/processes a young person for a violation of the law in lieu of an actual arrest (e.g., summons, citation, or notification to appear before a juvenile or youth court or similar authority).
- Do not record police contacts with juveniles where no offense has been committed (e.g., instructing children to move their ballgame from the street to the playground), or instances where juveniles are taken into custody for their own protection (i.e., the juvenile's welfare is endangered).
- Do not report as arrests callbacks or follow-up contacts with young offenders by officers for the purpose of determining their progress; the statistics are intended to measure law enforcement problems, not juvenile court activity.
- Juvenile arrest reporting: the FBI's UCR Program does not collect the identities of individuals, so laws or regulations on confidential treatment of the identity of juvenile offenders do not preclude collecting arrest information for UCR purposes or an agency's administrative use.
- Where juvenile records are kept in a juvenile bureau, youth bureau, or other special office and are not readily available, the manual offers two solutions: (1) route the arrest report (or a copy) from the juvenile or youth office through the main records operation so the necessary information can be retrieved; or (2) route a statistical slip showing the required NIBRS information, but not the name of the juvenile, to the employee who prepares NIBRS arrestee reports.

**Value definitions:**

| Code | Value | Manual's definition or clarification |
|---|---|---|
| H | Handled Within Department | "released to parents, released with warning, etc." |
| R | Referred to Other Authorities | "turned over to juvenile court, probation department, welfare agency, other police agency, criminal or adult court, etc." |

**Examples:**
- A 13-year-old arrested for vandalizing a school and released to his parents with a warning: H = Handled Within Department.
- A 17-year-old arrested for murder and turned over to the adult court for trial as an adult: R = Referred to Other Authorities.
